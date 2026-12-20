using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Core.Assets;
using tusdotnet;
using tusdotnet.Interfaces;
using tusdotnet.Models;
using tusdotnet.Models.Configuration;
using tusdotnet.Models.Expiration;
using tusdotnet.Stores;

namespace PhotoLibrary.Server.Uploads;

/// <summary>
/// Resumable uploads with the tus protocol (https://tus.io) at <c>/api/v1/uploads</c>:
/// <list type="number">
/// <item>POST: the phone says how big the file is and sends its name and hash. The server checks
/// everything it can before any data is sent, and answers with the upload's URL.</item>
/// <item>PATCH: the phone sends the bytes, in one or more pieces.</item>
/// <item>HEAD: after a broken connection, the phone asks "how many bytes do you have?" and continues from there.</item>
/// </list>
/// Unfinished uploads are kept in uploads/tmp.
/// </summary>
public static class UploadSetup
{
    public const string Path = "/uploads";

    public static IServiceCollection AddPhotoLibraryUploads(this IServiceCollection services)
    {
        services.AddSingleton<IDiskSpace, DiskSpace>();
        services.AddSingleton<LibraryPathBuilder>();

        // Photos without a time zone in their EXIF are read in the server's own time zone.
        services.AddSingleton(_ => new TakenDateReader(TimeZoneInfo.Local));

        services.AddScoped<UploadLimitService>();
        services.AddScoped<UploadStartChecker>();
        services.AddScoped<UploadIngestService>();
        services.AddScoped<CompletedUploadSaver>();
        services.AddSingleton(sp => new ServerStopping(sp.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping));

        // Deletes expired unfinished uploads at start and then regularly. Registered after the storage
        // set-up, so uploads/tmp already exists when it first runs.
        services.AddSingleton<UploadCleanup>();
        services.AddHostedService<UploadCleanupHostedService>();
        return services;
    }

    /// <summary>Maps the tus endpoint into the <c>/api/v1</c> group, so it needs a login like the rest.</summary>
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapTus(Path, CreateConfigurationAsync).RequireAuthorization(AccessPolicies.MemberOnly); // the admin has no library: no upload (403)
    }

    /// <summary>tusdotnet asks for the settings on every request.</summary>
    private static Task<DefaultTusConfiguration> CreateConfigurationAsync(HttpContext httpContext)
    {
        var services = httpContext.RequestServices;
        var options = services.GetRequiredService<IOptions<PhotoLibraryOptions>>().Value;
        var layout = services.GetRequiredService<StorageLayout>();

        AllowLargeRequestBody(httpContext);

        var config = new DefaultTusConfiguration
        {
            Store = UploadStore.Open(layout.UploadsTmp, GetUserId(httpContext.User)),

            // tusdotnet answers 413 by itself when a file is bigger than this.
            MaxAllowedUploadSizeInBytesLong = options.MaxUploadSizeMb * 1024L * 1024,

            // "Sliding": the timer starts again every time data arrives, so a slow upload of a big
            // video is not deleted while it is still going. Expired uploads are deleted by UploadCleanup.
            Expiration = new SlidingExpiration(TimeSpan.FromHours(options.UploadExpirationHours)),

            // Not allowed: "concatenation" (joining several uploads into one file), which would make
            // the limit checks much harder, and "defer length", because we must know the size at the start.
            AllowedExtensions = TusExtensions.All.Except(TusExtensions.Concatenation, TusExtensions.CreationDeferLength),

            Events = new Events
            {
                OnAuthorizeAsync = AuthorizeAsync,
                OnBeforeCreateAsync = BeforeCreateAsync,
                OnFileCompleteAsync = FileCompleteAsync,
            },
        };

        return Task.FromResult(config);
    }

    /// <summary>
    /// Every request that names an upload (PATCH, HEAD, DELETE) must come from the user who started it.
    /// For someone else's upload we answer 404, so nobody can even find out that the upload exists.
    /// </summary>
    private static Task AuthorizeAsync(AuthorizeContext context)
    {
        // The route already needs a member (403 for the admin). This is the second wall, inside tus itself.
        if (!IsMember(context.HttpContext.User))
        {
            context.FailRequest(HttpStatusCode.Forbidden);
            return Task.CompletedTask;
        }

        if (context.Intent is IntentType.CreateFile or IntentType.GetOptions)
        {
            return Task.CompletedTask; // no upload named yet
        }

        var userId = GetUserId(context.HttpContext.User);
        if (userId is null
            || !UploadFileId.TryGetOwner(context.FileId, out var ownerId)
            || ownerId != userId)
        {
            context.FailRequest(HttpStatusCode.NotFound);
        }

        return Task.CompletedTask;
    }

    /// <summary>Runs the checks in <see cref="UploadStartChecker"/> before an upload is created.</summary>
    private static async Task BeforeCreateAsync(BeforeCreateContext context)
    {
        var userId = GetUserId(context.HttpContext.User);
        if (userId is null)
        {
            context.FailRequest(HttpStatusCode.Unauthorized);
            return;
        }

        if (!IsMember(context.HttpContext.User))
        {
            context.FailRequest(HttpStatusCode.Forbidden);
            return;
        }

        var checker = context.HttpContext.RequestServices.GetRequiredService<UploadStartChecker>();
        var refusal = await checker.CheckAsync(userId.Value, context.UploadLength, context.Metadata, context.CancellationToken);
        if (refusal is not null)
        {
            context.FailRequest(refusal.StatusCode, refusal.Message);
        }
    }

    /// <summary>
    /// Runs once, when the last byte of an upload has arrived (inside the last PATCH request).
    /// Saves the file with <see cref="CompletedUploadSaver"/>, which also removes it from uploads/tmp
    /// (or keeps it there for the next start, if the server is shutting down).
    /// <para>
    /// The answer to the phone is always the normal tus answer, whatever happens here. The phone
    /// learns the result by calling assets/check afterwards (see "Confirming an upload" in docs/plan.md).
    /// </para>
    /// </summary>
    private static async Task FileCompleteAsync(FileCompleteContext context)
    {
        var services = context.HttpContext.RequestServices;

        // Not the request's token: if the phone disconnects right after the last byte, the file is
        // complete and we still want to save it. We only stop when the server itself shuts down.
        var stopping = services.GetRequiredService<ServerStopping>().Token;

        var saver = services.GetRequiredService<CompletedUploadSaver>();
        await saver.SaveAsync(context.Store, context.FileId, GetDeviceId(context.HttpContext.User), stopping);
    }

    /// <summary>
    /// Kestrel refuses request bodies over about 30 MB by default. For uploads that is too small,
    /// so we turn it off for this endpoint only. It is still safe: tusdotnet never accepts more bytes
    /// than the size given at the start, and that size is limited by MaxUploadSizeMb.
    /// </summary>
    private static void AllowLargeRequestBody(HttpContext httpContext)
    {
        var bodySize = httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (bodySize is { IsReadOnly: false })
        {
            bodySize.MaxRequestBodySize = null;
        }
    }

    /// <summary>Only a member (role User) may upload: the admin has no library.</summary>
    private static bool IsMember(ClaimsPrincipal user) => user.FindFirstValue(AuthClaims.Role) == PhotoLibrary.Contracts.Auth.Roles.User;

    private static Guid? GetUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AuthClaims.UserId), out var id) ? id : null;

    private static Guid? GetDeviceId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AuthClaims.DeviceId), out var id) ? id : null;
}
