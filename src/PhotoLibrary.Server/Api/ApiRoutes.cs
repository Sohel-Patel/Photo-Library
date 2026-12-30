using Microsoft.Extensions.DependencyInjection.Extensions;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Admin;
using PhotoLibrary.Server.Assets;
using PhotoLibrary.Server.Auth;
using PhotoLibrary.Server.Devices;
using PhotoLibrary.Server.Invites;
using PhotoLibrary.Server.Uploads;

namespace PhotoLibrary.Server.Api;

public static class ApiRoutes
{
    /// <summary>The services behind the API endpoints. (Request body checks: AddValidation in ServerHost.)</summary>
    public static IServiceCollection AddPhotoLibraryApi(this IServiceCollection services)
    {
        services.AddScoped<AssetCheckService>();
        services.AddScoped<TimelineService>();
        services.AddScoped<AssetFileService>();
        services.AddSingleton<FileUrlService>();
        services.AddScoped<LibraryReportService>();
        services.AddScoped<PairingService>();
        services.AddScoped<DeviceService>();
        services.AddScoped<InviteService>();
        services.AddScoped<UserAdminService>();
        services.AddScoped<EncryptionAdminService>();
        services.AddHostedService<AdminLibraryWarning>(); // after the database: it counts what the admin account owns
        services.TryAddSingleton<IHostNameResolver, DnsHostNameResolver>(); // tests replace it with a made-up one
        services.AddSingleton<PairingAddressPicker>();
        services.AddAuthRateLimits();
        return services;
    }

    /// <summary>
    /// Maps every endpoint under <c>/api/v1</c>. Every endpoint has exactly ONE access level (task 4.6d, see <see cref="AccessPolicies"/>), or is open
    /// to everybody with <c>AllowAnonymous()</c> (only server info, the server's proof, setup, login, refresh, pairing, the invite peek and accept, and the signed file links).
    /// </summary>
    public static WebApplication MapPhotoLibraryApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1"); // no rule for the whole group: every endpoint or group below names its own access level (see AccessPolicies)

        ServerEndpoints.Map(api.MapGroup("/server")); // info and prove: nobody logged in; status and key: a member
        SetupEndpoints.Map(api);
        AuthEndpoints.Map(api.MapGroup("/auth"));
        AssetEndpoints.Map(api.MapGroup("/assets").RequireAuthorization(AccessPolicies.MemberOnly));
        FileEndpoints.Map(api.MapGroup("/files").AllowAnonymous()); // signed links: the link is the proof, not a token
        TimelineEndpoints.Map(api.MapGroup("/timeline").RequireAuthorization(AccessPolicies.MemberOnly));
        TrashEndpoints.Map(api.MapGroup("/trash").RequireAuthorization(AccessPolicies.MemberOnly));
        DeviceEndpoints.Map(api.MapGroup("/devices"));
        InviteEndpoints.MapPublic(api.MapGroup("/invites")); // no login: the one-time code is the proof
        UploadSetup.Map(api);
        AdminEndpoints.Map(api.MapGroup("/admin").RequireAuthorization(AccessPolicies.AdminOnly));

        return app;
    }
}
