using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Core.Storage;
using PhotoLibrary.Server.Auth;
using tusdotnet;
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
        services.AddScoped<UploadLimitService>();
        services.AddScoped<UploadStartChecker>();
        return services;
    }

    /// <summary>Maps the tus endpoint into the <c>/api/v1</c> group, so it needs a login like the rest.</summary>
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapTus(Path, CreateConfigurationAsync);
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
            Store = new TusDiskStore(
                layout.UploadsTmp,
                deletePartialFilesOnConcat: true,
                TusDiskBufferSize.Default,
                new UploadFileIdProvider(GetUserId(httpContext.User))),

            // tusdotnet answers 413 by itself when a file is bigger than this.
            MaxAllowedUploadSizeInBytesLong = options.MaxUploadSizeMb * 1024L * 1024,

            // "Sliding": the timer starts again every time data arrives, so a slow upload of a big
            // video is not deleted while it is still going. Clean-up of expired uploads: step 5d.
            Expiration = new SlidingExpiration(TimeSpan.FromHours(options.UploadExpirationHours)),

            // Not allowed: "concatenation" (joining several uploads into one file), which would make
            // the limit checks much harder, and "defer length", because we must know the size at the start.
            AllowedExtensions = TusExtensions.All.Except(TusExtensions.Concatenation, TusExtensions.CreationDeferLength),

            Events = new Events
            {
                OnAuthorizeAsync = AuthorizeAsync,
                OnBeforeCreateAsync = BeforeCreateAsync,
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

        var checker = context.HttpContext.RequestServices.GetRequiredService<UploadStartChecker>();
        var refusal = await checker.CheckAsync(userId.Value, context.UploadLength, context.Metadata, context.CancellationToken);
        if (refusal is not null)
        {
            context.FailRequest(refusal.StatusCode, refusal.Message);
        }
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

    private static Guid? GetUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(AuthClaims.UserId), out var id) ? id : null;
}
