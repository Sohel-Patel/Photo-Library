using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.Web;
using PhotoLibrary.Web.Auth;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// The app is served by the server, so the API is at the same address as the page.
var serverAddress = new Uri(builder.HostEnvironment.BaseAddress);

// Login and tokens (see PhotoLibrary.UI/Auth). In the browser there is one app per tab, so "scoped" = one per tab.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<ITokenStore, LocalStorageTokenStore>();
builder.Services.AddScoped<ICrossTabLock, BrowserCrossTabLock>();
builder.Services.AddScoped(services => new AuthSession(
    new HttpClient { BaseAddress = serverAddress }, // login and refresh: no token handler in front
    services.GetRequiredService<ITokenStore>(),
    services.GetRequiredService<ICrossTabLock>(),
    services.GetRequiredService<TimeProvider>()));

// The HttpClient for pages: adds the access token and refreshes it when needed.
builder.Services.AddScoped(services => new ApiClient(
    new HttpClient(new AuthorizingHandler(services.GetRequiredService<AuthSession>()) { InnerHandler = new HttpClientHandler() })
    {
        BaseAddress = serverAddress,
    }));

builder.Services.AddAuthorizationCore();
builder.Services.AddScoped<PhotoLibraryAuthStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(services => services.GetRequiredService<PhotoLibraryAuthStateProvider>());

var host = builder.Build();
await host.Services.GetRequiredService<AuthSession>().StartAsync(CancellationToken.None); // plans the next refresh
await host.RunAsync();
