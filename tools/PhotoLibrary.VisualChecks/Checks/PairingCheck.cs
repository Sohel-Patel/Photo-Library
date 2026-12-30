using System.Globalization;
using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;
using PhotoLibrary.Contracts.Auth;
using PhotoLibrary.Contracts.Devices;
using PhotoLibrary.Contracts.Setup;
using PhotoLibrary.VisualChecks.Accounts;

namespace PhotoLibrary.VisualChecks.Checks;

/// <summary>
/// Task 3.5 (pairing a phone with a QR code). So far only <b>Part A, the web page</b> (step 3.5b); the phone parts B and C come
/// with 3.5e. It never opens <c>.devdata</c>: it starts its own small NEW server (<see cref="CopyServer"/>, temp folder prefix
/// <c>3.5-</c>) with <c>--PairingAddresses:0 http://127.0.0.1:5999</c> (the page is opened at <c>localhost</c>, which must never go
/// into a QR code, so the setting gives the code its address) and <c>--Auth:PairingCodeMinutes 1</c> (so "expired" can be seen).
/// The dev login is only used to make that server's first account and to log in through the page.
/// <para>
/// At desktop (1280 x 800) and phone size (390 x 844, touch): the top bar link, the page, no code before the click, "Show QR code",
/// the QR picture READ BACK with ZXing from a screenshot and compared with the link the API made, no password and no user name and
/// no <c>localhost</c> in it, the addresses as text, the countdown, "Make a new code" cancels the old one, a phone uses the code
/// (the page names it), "That was not me" (the phone's login ends), leaving the page cancels the code, an expired code (desktop),
/// and the <c>/pair</c> page (it shows the "open the app" text and sends the secret code nowhere).
/// </para>
/// </summary>
public sealed partial class PairingCheck : IVisualCheck
{
    private const string ServerName = "Pairing PC";
    private const string FixedAddress = "http://127.0.0.1:5999";
    private static readonly LocatorWaitForOptions Opts = new() { Timeout = 30_000 };

    public string Name => "3.5";

    public string Description =>
        "Pairing with a QR code. Part A (web): top bar link, QR read back with ZXing, no secrets or localhost in it, new code cancels the old, "
        + "a phone is named, \"That was not me\", leaving cancels, expired, /pair page sends nothing, calm \"too many tries\" on the login page. "
        + "Part B (the phone): scanner + Back, pair, used / expired / cancelled / other server / public http / not a code, already logged in, "
        + "\"too many tries\". Part C: the Release app has no Debug-only code (scan file, engine page, backup engine)";

    public bool NeedsLogin => false;

    private CheckRun _run = null!;
    private DevCredentials _credentials = null!;
    private HttpClient _anonymous = null!;

    /// <summary>
    /// The parts to run, from <c>PL_CHECK_35_PARTS</c> (for example <c>B</c>). Only for hunting a failure: a formal run has all three, <c>ABC</c>.
    /// </summary>
    internal static string PartsToRun(string? setting) =>
        string.IsNullOrWhiteSpace(setting) ? "ABC" : new string([.. setting.ToUpperInvariant().Where(letter => letter is 'A' or 'B' or 'C').Distinct()]);

    public async Task RunAsync(CheckRun run, DevApi? api, CancellationToken cancellationToken)
    {
        if (!DevCredentials.TryRead(DevCredentials.ReadFromEnvironment, out var credentials, out var credentialsError))
        {
            throw new VisualCheckException(credentialsError);
        }

        _run = run;
        _credentials = credentials!;
        var repoRoot = TempServer.FindRepoRoot(AppContext.BaseDirectory);
        var parts = PartsToRun(Environment.GetEnvironmentVariable("PL_CHECK_35_PARTS"));
        if (parts != "ABC")
        {
            run.Note($"NOT a formal run: only part(s) {parts} (PL_CHECK_35_PARTS)");
        }

        var leftovers = StorageCopy.DeleteLeftovers(StorageCopy.DefaultParent);
        if (leftovers > 0)
        {
            run.Note($"deleted {leftovers} leftover temp folder(s) of an earlier run that crashed");
        }

        if (parts.Contains('A'))
        {
            await PartARunAsync(repoRoot, cancellationToken);
        }

        if (parts.Contains('B'))
        {
            await PartBAsync(repoRoot, cancellationToken);
        }

        if (parts.Contains('C'))
        {
            await PartCAsync(repoRoot, cancellationToken);
        }

        _run.CheckBrowserErrors();
        run.Check(StorageCopy.FindLeftovers(StorageCopy.DefaultParent).Count == 0, "No temp copy is left behind");
    }

    private async Task PartARunAsync(string repoRoot, CancellationToken cancellationToken)
    {
        var run = _run;
        var copy = StorageCopy.CreateEmpty(StorageCopy.DefaultParent, StorageCopy.PrefixOfCheck35);
        CopyServer? server = null;
        try
        {
            // The login limit is small here, so the login page's calm "too many tries" message can be seen (the end of Part A).
            server = await CopyServer.StartAsync(
                repoRoot,
                copy,
                [
                    "--PairingAddresses:0", FixedAddress, "--Auth:PairingCodeMinutes", "1", "--Auth:LoginAttemptsPerMinute", "5",
                    // With HTTPS the QR code also holds the server's key (task 5.4e), so it has more dots: it must still be read back.
                    "--HttpsPort", PublishedServer.FindFreePort().ToString(CultureInfo.InvariantCulture),
                ],
                cancellationToken);
            _anonymous = new HttpClient { BaseAddress = server.Address };
            await CheckAccounts.SetUpAsync(_anonymous, _credentials, ServerName, cancellationToken);
            run.Check(true, "The check's own server is set up: an admin and the dev user as a member, made by an invite (a small new library, nothing from .devdata)");

            // The run's address is the dev server's, which is not running: this check talks to its own server.
            await PartAAsync(server.Address, "desktop", 1280, 800, isMobile: false, withExpiry: true, cancellationToken);
            await PartAAsync(server.Address, "phone", 390, 844, isMobile: true, withExpiry: false, cancellationToken);
            await PairPageAsync(server.Address);
            await LoginLimitOnTheWebPageAsync(server.Address);
        }
        finally
        {
            _anonymous?.Dispose();
            if (server is not null)
            {
                await server.DisposeAsync();
                run.Check(server.ProcessGone && server.PortFree, "The check's server is stopped and its port is free");
                run.Check(server.FolderDeleted, "The temp folder is deleted");
            }
        }
    }

    // The web login page: after too many tries from this computer the page says so calmly, not "wrong password".
    private async Task LoginLimitOnTheWebPageAsync(Uri server)
    {
        var page = await _run.NewPageAsync(390, 844, isMobile: true);
        _run.ExpectErrorAnswer("/api/v1/auth/login", 401);
        _run.ExpectErrorAnswer("/api/v1/auth/login", 429);
        await page.GotoAsync(Url(server, "/"));
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 30_000 });

        // A user name that does not exist: no account can be locked by these tries. At most 5 tries a minute are answered.
        var texts = new List<string>();
        for (var attempt = 1; attempt <= 14; attempt++)
        {
            await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync("nobody-at-all");
            await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync("not a password 1");
            // Wait for the server's answer to THIS try, so an error text left by the try before is never read.
            await page.RunAndWaitForResponseAsync(
                () => page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync(),
                r => r.Url.EndsWith("/api/v1/auth/login", StringComparison.Ordinal),
                new PageRunAndWaitForResponseOptions { Timeout = 30_000 });
            await page.WaitForFunctionAsync("() => !document.querySelector('form.login-form button[type=submit]').disabled");
            await page.Locator("form.login-form .error-box").WaitForAsync(Opts);
            var text = (await page.Locator("form.login-form .error-box").InnerTextAsync()).Trim();
            texts.Add(text);
            if (text.StartsWith("Too many tries", StringComparison.Ordinal))
            {
                break;
            }
        }

        var last = texts[^1];
        _run.Check(last == "Too many tries. Wait a minute and try again.", $"[login limit] After {texts.Count} tries the login page says \"{last}\"");
        _run.Check(texts.Count > 1 && texts[..^1].All(t => t.Contains("Wrong user name or password", StringComparison.Ordinal)),
            "[login limit] Before the limit, a wrong password still says \"Wrong user name or password\"");
        _run.Check(!last.Contains("Wrong", StringComparison.OrdinalIgnoreCase) && await page.Locator("form.login-form [role=alert]").CountAsync() == 1,
            "[login limit] The message is the form's one alert box, and it does not say \"wrong password\"");
        await _run.ScreenshotAsync(page, "A7-login-too-many-tries.png");
        _run.Check(await NothingSticksOutAsync(page), "[login limit] nothing sticks out to the side");
    }

    private static string Url(Uri server, string path) => new Uri(server, path.TrimStart('/')).AbsoluteUri;

    private static string CodeOf(string link) => Regex.Match(link, "[#&]code=([^&]+)").Groups[1].Value;

    /// <summary>Tries a code the way a phone does (no login). Returns the status and the problem title.</summary>
    private async Task<(HttpStatusCode Status, string? Title, PairResponse? Paired)> TryPairAsync(string code, string deviceName)
    {
        using var response = await _anonymous.PostAsJsonAsync("api/v1/devices/pair", new PairRequest { Code = code, DeviceName = deviceName });
        if (response.IsSuccessStatusCode)
        {
            return (response.StatusCode, null, await response.Content.ReadFromJsonAsync<PairResponse>());
        }

        using var problem = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        return (response.StatusCode, problem.RootElement.TryGetProperty("title", out var title) ? title.GetString() : null, null);
    }

    private async Task PartAAsync(Uri server, string size, int width, int height, bool isMobile, bool withExpiry, CancellationToken token)
    {
        var tag = $"[{size}]";
        var page = await _run.NewPageAsync(width, height, isMobile);
        var requests = new List<IRequest>();
        page.Request += (_, request) => requests.Add(request);
        _run.ExpectErrorAnswer("/api/v1/devices/pair", 401); // this check tries used / cancelled codes on purpose

        await PageLoginAsync(page, server);

        // ---- the top bar link and the page ----
        await page.GetByTestId("nav-connect-phone").ClickAsync();
        await page.GetByTestId("pairing-steps").WaitForAsync(Opts);
        _run.Check(page.Url.EndsWith("/connect-phone", StringComparison.Ordinal), $"{tag} the top bar link opens /connect-phone");
        _run.Check(await page.GetByTestId("show-qr").IsVisibleAsync() && await page.GetByTestId("pairing-qr").CountAsync() == 0,
            $"{tag} the page shows the steps and \"Show QR code\"; no QR code yet");
        _run.Check(!requests.Any(r => r.Url.Contains("pairing-codes", StringComparison.Ordinal)),
            $"{tag} opening the page made no code (no request to pairing-codes)");
        await _run.ScreenshotAsync(page, $"A1-page-{size}.png");

        // ---- Show QR code ----
        var created = await MakeCodeAsync(page, "show-qr");
        _run.Check(created is not null, $"{tag} \"Show QR code\" made a code (201)");
        if (created is null)
        {
            return;
        }

        var qr = page.GetByTestId("pairing-qr");
        await qr.WaitForAsync(Opts);
        await page.WaitForFunctionAsync("() => { const i = document.querySelector('[data-testid=pairing-qr]'); return i && i.complete && i.naturalWidth > 0; }");
        var decoded = QrReader.Decode(await qr.ScreenshotAsync());
        _run.Check(decoded == created.PairingLink, $"{tag} the QR picture on the page, read back with ZXing, is exactly the link the API made");
        var link = created.PairingLink;
        _run.Check(link.StartsWith(FixedAddress + "/pair#v=1&id=", StringComparison.Ordinal), $"{tag} the QR text starts with the setting's address and /pair#v=1&id=");
        _run.Check(!link.Contains("localhost", StringComparison.OrdinalIgnoreCase) && !link.Contains("127.0.0.1:" + server.Port, StringComparison.Ordinal),
            $"{tag} no localhost and no address of the page's own port in the QR (the page was opened at localhost)");
        _run.Check(!link.Contains(_credentials.Password, StringComparison.Ordinal) && !link.Contains(_credentials.UserName, StringComparison.OrdinalIgnoreCase),
            $"{tag} neither the password nor the user name is in the QR text");
        _run.Check(CodeOf(link).Length == 22, $"{tag} the secret code in it has 22 characters");
        _run.Check(Regex.IsMatch(link, @"&also=https%3A%2F%2Fk-[a-z2-7]{52}\.photolibrary\.invalid%3A\d+$"), $"{tag} the server's key is the last thing in it ({link.Length} characters in all)");
        _run.Check((await page.ContentAsync()).Contains(CodeOf(link), StringComparison.Ordinal) == false,
            $"{tag} the secret code is not written anywhere in the page's text (only inside the picture)");

        var addressTexts = await page.GetByTestId("pairing-address").AllInnerTextsAsync();
        _run.Check(addressTexts.Contains(FixedAddress), $"{tag} the address is also shown as text for typing: {string.Join(", ", addressTexts)}");
        var first = await page.GetByTestId("pairing-countdown").InnerTextAsync();
        _run.Check(Regex.IsMatch(first, @"\b(0:[3-5]\d|1:00)\b"), $"{tag} the minutes left are shown: \"{first}\"");
        await Task.Delay(2500, token);
        var later = await page.GetByTestId("pairing-countdown").InnerTextAsync();
        _run.Check(later != first, $"{tag} the countdown moves (\"{first}\" then \"{later}\")");
        await _run.ScreenshotAsync(page, $"A2-qr-{size}.png");
        _run.Check(await NothingSticksOutAsync(page), $"{tag} nothing sticks out to the side");

        // ---- Make a new code: the old one stops working ----
        var second = await MakeCodeAsync(page, "pairing-new-code");
        _run.Check(second is not null && second.Id != created.Id, $"{tag} \"Make a new code\" made another code");
        var old = await TryPairAsync(CodeOf(link), "Old phone");
        _run.Check(old.Status == HttpStatusCode.Unauthorized && old.Title == "This code is not valid.", $"{tag} the old code is refused: {(int)old.Status} \"{old.Title}\"");
        if (second is null)
        {
            return;
        }

        // ---- A phone uses the code ----
        var phoneName = $"Test phone {size}";
        var paired = await TryPairAsync(CodeOf(second.PairingLink), phoneName);
        _run.Check(paired.Status == HttpStatusCode.OK && paired.Paired is not null, $"{tag} a phone uses the new code (200 with tokens)");
        var connected = page.GetByTestId("pairing-connected");
        await connected.WaitForAsync(new LocatorWaitForOptions { Timeout = 8_000 });
        var connectedText = await connected.InnerTextAsync();
        _run.Check(connectedText.Contains($"{phoneName} is now connected", StringComparison.Ordinal), $"{tag} the page says \"{phoneName} is now connected\" within 8 s");
        _run.Check(await page.GetByTestId("pairing-qr").CountAsync() == 0, $"{tag} the QR code is gone from the page once it was used");
        await _run.ScreenshotAsync(page, $"A3-connected-{size}.png");
        var again = await TryPairAsync(CodeOf(second.PairingLink), "Second phone");
        _run.Check(again.Status == HttpStatusCode.Unauthorized && again.Title == "This code was already used.", $"{tag} the same code a second time: \"{again.Title}\"");

        // ---- "That was not me" ----
        await page.GetByTestId("pairing-not-me").ClickAsync();
        await page.GetByTestId("pairing-logged-out").WaitForAsync(Opts);
        _run.Check((await page.GetByTestId("pairing-logged-out").InnerTextAsync()).Contains($"{phoneName} was logged out", StringComparison.Ordinal),
            $"{tag} \"That was not me\" says the phone was logged out");
        using var refresh = await _anonymous.PostAsJsonAsync("api/v1/auth/refresh", new RefreshRequest { RefreshToken = paired.Paired!.Tokens.RefreshToken }, token);
        _run.Check(refresh.StatusCode == HttpStatusCode.Unauthorized, $"{tag} that phone can no longer refresh its login ({(int)refresh.StatusCode})");
        await _run.ScreenshotAsync(page, $"A4-not-me-{size}.png");

        // ---- Leaving the page cancels a code nobody used ----
        var third = await MakeCodeAsync(page, "pairing-new-code");
        // Wait for the page's own "cancel this code" request to be answered before a phone tries the code: probing at once raced
        // with it (seen once in the 4.3 gate: the probe came first and the phone paired).
        await page.RunAndWaitForResponseAsync(
            () => page.GetByTestId("nav-photos").ClickAsync(),
            response => response.Request.Method == "DELETE" && response.Url.Contains("/pairing-codes/", StringComparison.Ordinal),
            new PageRunAndWaitForResponseOptions { Timeout = 15_000 });
        await page.GetByTestId("timeline").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Attached, Timeout = 30_000 }); // the library is empty: the grid has no height
        var cancelled = false;
        for (var i = 0; i < 10 && !cancelled; i++)
        {
            var probe = await TryPairAsync(CodeOf(third!.PairingLink), "Late phone");
            cancelled = probe.Status == HttpStatusCode.Unauthorized;
            if (!cancelled)
            {
                break; // it paired: the code was NOT cancelled
            }
        }

        _run.Check(cancelled, $"{tag} leaving the page cancelled its code (a phone that tries it afterwards is refused)");

        // ---- Expired (the code lives 1 minute in this run) ----
        if (withExpiry)
        {
            await page.GetByTestId("nav-connect-phone").ClickAsync();
            await MakeCodeAsync(page, "show-qr");
            await page.GetByTestId("pairing-expired").WaitForAsync(new LocatorWaitForOptions { Timeout = 90_000 });
            _run.Check((await page.GetByTestId("pairing-expired").InnerTextAsync()).Contains("This code has expired.", StringComparison.Ordinal),
                $"{tag} after 1 minute the page says \"This code has expired.\" and offers a new code");
            await _run.ScreenshotAsync(page, $"A5-expired-{size}.png");
        }
    }

    // Clicks the button that makes a code and returns the API's answer.
    private static async Task<PairingCodeResponse?> MakeCodeAsync(IPage page, string buttonTestId)
    {
        var response = await page.RunAndWaitForResponseAsync(
            () => page.GetByTestId(buttonTestId).ClickAsync(),
            r => r.Url.EndsWith("/api/v1/devices/pairing-codes", StringComparison.Ordinal) && r.Request.Method == "POST",
            new PageRunAndWaitForResponseOptions { Timeout = 30_000 });
        return response.Status == 201 ? (await response.JsonAsync())?.Deserialize<PairingCodeResponse>(new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)) : null;
    }

    private async Task PageLoginAsync(IPage page, Uri server)
    {
        await page.GotoAsync(Url(server, "/"));
        await page.WaitForURLAsync("**/login**", new PageWaitForURLOptions { Timeout = 30_000 });
        await page.GetByLabel("User name", new PageGetByLabelOptions { Exact = true }).FillAsync(_credentials.UserName);
        await page.GetByLabel("Password", new PageGetByLabelOptions { Exact = true }).FillAsync(_credentials.Password);
        await page.GetByRole(AriaRole.Button, new PageGetByRoleOptions { Name = "Log in" }).ClickAsync();
        await page.GetByTestId("user-name").WaitForAsync(Opts);
    }

    private static async Task<bool> NothingSticksOutAsync(IPage page) =>
        await page.EvaluateAsync<bool>("() => document.documentElement.scrollWidth <= document.documentElement.clientWidth");

    // ---- the /pair page (a phone's camera app opens the QR link in a browser) ----
    private async Task PairPageAsync(Uri server)
    {
        var page = await _run.NewPageAsync(390, 844, isMobile: true);
        var requests = new List<IRequest>();
        page.Request += (_, request) => requests.Add(request);
        const string secret = "SECRETSECRETSECRETSE1";
        await page.GotoAsync(Url(server, $"/pair#v=1&id=00000000000000000000000000000001&code={secret}"));
        await page.GetByTestId("pair-instructions").WaitForAsync(Opts);
        var text = await page.GetByTestId("pair-instructions").InnerTextAsync();
        _run.Check(text.Contains("Scan QR code", StringComparison.Ordinal), "[/pair] the page tells the person to open the app and tap \"Scan QR code\" (no login needed)");
        _run.Check(!requests.Any(r => r.Url.Contains(secret, StringComparison.Ordinal) || (r.PostData ?? "").Contains(secret, StringComparison.Ordinal)),
            "[/pair] no request carries the secret code (the part after # is never sent)");
        _run.Check(!requests.Any(r => r.Url.Contains("/devices/", StringComparison.Ordinal)), "[/pair] the page asks the server nothing about devices or codes");
        await _run.ScreenshotAsync(page, "A6-pair-page-phone.png");
        _run.Check(await NothingSticksOutAsync(page), "[/pair] nothing sticks out to the side");
    }
}
