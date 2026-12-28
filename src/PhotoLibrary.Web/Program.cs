using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using PhotoLibrary.UI.Account;
using PhotoLibrary.UI.Admin;
using PhotoLibrary.UI.Auth;
using PhotoLibrary.UI.Pairing;
using PhotoLibrary.UI.Setup;
using PhotoLibrary.UI.Timeline;
using PhotoLibrary.UI.Trash;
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
HttpClient CreatePageHttpClient(IServiceProvider services) =>
    new(new AuthorizingHandler(services.GetRequiredService<AuthSession>()) { InnerHandler = new HttpClientHandler() })
    {
        BaseAddress = serverAddress,
    };

builder.Services.AddScoped(services => new ApiClient(CreatePageHttpClient(services)));

// What the server says about itself (name, setup done?), shared by the start gate, the pages and the setup wizard.
builder.Services.AddScoped<ServerInfoState>();

// The setup wizard: its API calls, and the wizard itself (one per tab, it keeps what the person typed).
builder.Services.AddScoped(services => new SetupClient(CreatePageHttpClient(services)));
builder.Services.AddScoped<SetupWizard>();

// The photo grid's API calls. The grid's state (TimelineState) is NOT registered here: the grid makes a fresh one each
// time it is shown, so photos of one person are never left over for the next person who logs in on the same tab.
builder.Services.AddScoped(services => new TimelineClient(CreatePageHttpClient(services)));

// The trash's API calls (move to trash from the viewer, and the Trash page).
builder.Services.AddScoped(services => new TrashClient(CreatePageHttpClient(services)));

// "Connect a phone": the API calls, and the page's state (one per tab; the page leaves no code behind when it is closed).
builder.Services.AddScoped(services => new PairingClient(CreatePageHttpClient(services)));
// The admin's pages (users, report) and "Change my password" (task 4.6e): only their API calls. Each page makes its own state.
builder.Services.AddScoped(services => new AdminClient(CreatePageHttpClient(services)));
builder.Services.AddScoped(services => new PasswordClient(CreatePageHttpClient(services)));
// "Forgot password?" (task 4.10): nobody is logged in, so no token handler in front.
builder.Services.AddScoped(_ => new RecoveryClient(new HttpClient { BaseAddress = serverAddress }));

builder.Services.AddScoped(services => new PairingPageState(services.GetRequiredService<PairingClient>(), services.GetRequiredService<TimeProvider>()));

builder.Services.AddAuthorizationCore();
builder.Services.AddScoped<PhotoLibraryAuthStateProvider>();
builder.Services.AddScoped<AuthenticationStateProvider>(services => services.GetRequiredService<PhotoLibraryAuthStateProvider>());

var host = builder.Build();
await host.Services.GetRequiredService<AuthSession>().StartAsync(CancellationToken.None); // plans the next refresh
await host.RunAsync();
