using System.Text.RegularExpressions;
using PhotoLibrary.Server.Security;
using PhotoLibrary.Server.Tests.WindowsService;

namespace PhotoLibrary.Server.Tests.Security;

/// <summary>
/// Task 4.3b: the phone app's page has its own policy (a meta tag). It must stay the server's policy, except for the two written-down
/// differences. When someone changes one policy and forgets the other, this fails.
/// </summary>
public sealed class PhonePagePolicyMatchesServerTests
{
    private static Dictionary<string, string> Parse(string policy) =>
        policy.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(part => part.Split(' ')[0], part => part.Contains(' ') ? part[(part.IndexOf(' ') + 1)..] : "");

    private static Dictionary<string, string> PhonePolicy()
    {
        var page = RepoFiles.Read("src", "PhotoLibrary.Mobile", "wwwroot", "index.html");
        var match = Regex.Match(page, @"<meta\s+http-equiv=""Content-Security-Policy""\s+content=""([^""]*)""", RegexOptions.IgnoreCase);
        Assert.True(match.Success);
        return Parse(match.Groups[1].Value);
    }

    [Fact]
    public void ThePhonePolicy_IsTheServerPolicy_ExceptForTwoWrittenDownDifferences()
    {
        var server = Parse(SecurityHeaders.ContentSecurityPolicy);
        var phone = PhonePolicy();

        // Difference 1: the app has no WebAssembly.
        Assert.Equal("'self' 'wasm-unsafe-eval'", server["script-src"]);
        Assert.Equal("'self'", phone["script-src"]);
        // Difference 2: a meta tag cannot carry frame-ancestors.
        Assert.True(server.ContainsKey("frame-ancestors"));
        Assert.False(phone.ContainsKey("frame-ancestors"));

        server.Remove("script-src");
        server.Remove("frame-ancestors");
        phone.Remove("script-src");

        Assert.Equal(server.OrderBy(p => p.Key), phone.OrderBy(p => p.Key));
    }
}
