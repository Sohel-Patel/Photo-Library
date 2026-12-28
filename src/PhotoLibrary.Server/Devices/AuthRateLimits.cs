using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Devices;

/// <summary>
/// Limits on the endpoints that let someone in without a login: <c>POST /api/v1/devices/pair</c> (a phone logs in with a
/// QR code), <c>POST /api/v1/auth/login</c> (a password) and the two invite endpoints (<c>invites/peek</c>, <c>invites/accept</c>:
/// a new family member), and on <c>POST /api/v1/server/prove</c> (the server proves who it is, task 4.9) and <c>POST /api/v1/auth/recover</c> (the admin's recovery code, task 4.10, <c>Auth:RecoveryAttemptsPerMinute</c>). From one network address, at most <c>Auth:PairAttemptsPerMinute</c> / <c>Auth:LoginAttemptsPerMinute</c> /
/// <c>Auth:InviteAttemptsPerMinute</c> / <c>Auth:ProofAttemptsPerMinute</c> tries per minute are answered; more get 429 with a
/// <c>Retry-After</c> header. Every try counts, right or wrong. Pairing, login, the invites and the proof each have their own counter.
/// <para>
/// The pairing code cannot be guessed (128 random bits) and a password is protected by the lockout of the account, so these
/// limits are a second wall: they stop a flood of tries and keep the log and the database quiet. The lockout of the account
/// stays exactly as it is (it counts wrong passwords per account; this limit counts tries per network address).
/// </para>
/// </summary>
public static class AuthRateLimits
{
    /// <summary>The name of the policy that <c>DeviceEndpoints</c> puts on <c>POST /pair</c>.</summary>
    public const string PairPolicy = "pair";

    /// <summary>The name of the policy that <c>AuthEndpoints</c> puts on <c>POST /login</c>.</summary>
    public const string LoginPolicy = "login";

    /// <summary>The name of the policy that <c>InviteEndpoints</c> puts on <c>POST invites/peek</c> and <c>POST invites/accept</c> (one counter for both).</summary>
    public const string InvitePolicy = "invite";

    /// <summary>The name of the policy that <c>ServerEndpoints</c> puts on <c>POST server/prove</c>.</summary>
    public const string ProofPolicy = "proof";

    /// <summary>The name of the policy that <c>AuthEndpoints</c> puts on <c>POST auth/recover</c> (the admin's recovery code, task 4.10).</summary>
    public const string RecoverPolicy = "recover";

    public const string TooManyTriesMessage = "Too many tries. Wait a minute and try again.";

    public static IServiceCollection AddAuthRateLimits(this IServiceCollection services)
    {
        services.AddRateLimiter(limiter =>
        {
            // The number is read at the time of the request, so it always comes from the settings (and a test can change it).
            limiter.AddPolicy(PairPolicy, httpContext =>
                PerClient(httpContext, options => options.PairAttemptsPerMinute));
            limiter.AddPolicy(LoginPolicy, httpContext =>
                PerClient(httpContext, options => options.LoginAttemptsPerMinute));
            limiter.AddPolicy(InvitePolicy, httpContext =>
                PerClient(httpContext, options => options.InviteAttemptsPerMinute));
            limiter.AddPolicy(ProofPolicy, httpContext =>
                PerClient(httpContext, options => options.ProofAttemptsPerMinute));
            limiter.AddPolicy(RecoverPolicy, httpContext =>
                PerClient(httpContext, options => options.RecoveryAttemptsPerMinute));

            limiter.OnRejected = async (context, cancellationToken) =>
            {
                var http = context.HttpContext;
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                var what = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName switch
                {
                    LoginPolicy => "Login",
                    InvitePolicy => "Invite",
                    ProofPolicy => "Server proof",
                    RecoverPolicy => "Recovery",
                    _ => "Pairing",
                };
                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AuthRateLimits))
                    .LogWarning("{What} refused: too many tries from {Client}", what, ClientKey(http)); // never a code or a password
                await http.Response.WriteAsJsonAsync(
                    new ProblemDetails { Status = StatusCodes.Status429TooManyRequests, Title = TooManyTriesMessage },
                    cancellationToken);
            };
        });
        return services;
    }

    private static RateLimitPartition<string> PerClient(HttpContext httpContext, Func<AuthOptions, int> permits)
    {
        var limit = permits(httpContext.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value);
        return RateLimitPartition.GetFixedWindowLimiter(ClientKey(httpContext), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = limit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0, // too many: refuse at once, do not wait
        });
    }

    /// <summary>The caller's network address (an IPv4 address written the IPv6 way counts as the IPv4 one).</summary>
    private static string ClientKey(HttpContext httpContext)
    {
        var address = httpContext.Connection.RemoteIpAddress;
        if (address is null)
        {
            return "unknown";
        }

        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }
}
