using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using PhotoLibrary.Core.Configuration;

namespace PhotoLibrary.Server.Devices;

/// <summary>
/// A limit on <c>POST /api/v1/devices/pair</c>, the one endpoint that logs a phone in without a password and without a
/// login. At most <c>Auth:PairAttemptsPerMinute</c> tries per minute from one network address; more get 429 with a
/// <c>Retry-After</c> header. The code itself cannot be guessed (128 random bits), so this limit is a second wall: it stops
/// a flood of tries and keeps the log and the database quiet. Every try counts, right or wrong.
/// Login has no such limit (it has the lockout of the account instead): a pairing code has no account to lock.
/// </summary>
public static class PairRateLimit
{
    /// <summary>The name of the policy that <c>DeviceEndpoints</c> puts on <c>POST /pair</c>.</summary>
    public const string PolicyName = "pair";

    public const string TooManyTriesMessage = "Too many tries. Wait a minute and try again.";

    public static IServiceCollection AddPairRateLimit(this IServiceCollection services)
    {
        services.AddRateLimiter(limiter =>
        {
            limiter.AddPolicy(PolicyName, httpContext =>
            {
                // Read at the time of the request, so the number always comes from the settings (and a test can change it).
                var permits = httpContext.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.PairAttemptsPerMinute;
                return RateLimitPartition.GetFixedWindowLimiter(ClientKey(httpContext), _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permits,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0, // too many: refuse at once, do not wait
                });
            });

            limiter.OnRejected = async (context, cancellationToken) =>
            {
                var http = context.HttpContext;
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    http.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(PairRateLimit))
                    .LogWarning("Pairing refused: too many tries from {Client}", ClientKey(http)); // never the code
                await http.Response.WriteAsJsonAsync(
                    new ProblemDetails { Status = StatusCodes.Status429TooManyRequests, Title = TooManyTriesMessage },
                    cancellationToken);
            };
        });
        return services;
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
