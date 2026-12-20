using Microsoft.Extensions.DependencyInjection.Extensions;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Server.Admin;
using PhotoLibrary.Server.Assets;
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
        services.TryAddSingleton<IHostNameResolver, DnsHostNameResolver>(); // tests replace it with a made-up one
        services.AddSingleton<PairingAddressPicker>();
        services.AddAuthRateLimits();
        return services;
    }

    /// <summary>
    /// Maps every endpoint under <c>/api/v1</c>. Safe by default: every endpoint needs a logged-in
    /// user, unless it says <c>AllowAnonymous()</c> (only server info, setup, login, refresh and the signed file links do).
    /// </summary>
    public static WebApplication MapPhotoLibraryApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1").RequireAuthorization();

        ServerEndpoints.Map(api.MapGroup("/server"));
        SetupEndpoints.Map(api);
        AuthEndpoints.Map(api.MapGroup("/auth"));
        AssetEndpoints.Map(api.MapGroup("/assets"));
        FileEndpoints.Map(api.MapGroup("/files").AllowAnonymous()); // signed links: the link is the proof, not a token
        TimelineEndpoints.Map(api.MapGroup("/timeline"));
        TrashEndpoints.Map(api.MapGroup("/trash"));
        DeviceEndpoints.Map(api.MapGroup("/devices"));
        InviteEndpoints.MapPublic(api.MapGroup("/invites")); // no login: the one-time code is the proof
        UploadSetup.Map(api);
        AdminEndpoints.Map(api.MapGroup("/admin").RequireAuthorization(policy => policy.RequireRole(Roles.Admin)));

        return app;
    }
}
