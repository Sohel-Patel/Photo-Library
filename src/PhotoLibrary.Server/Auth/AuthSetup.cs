using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using PhotoLibrary.Core.Configuration;
using PhotoLibrary.Data;
using PhotoLibrary.Data.Entities;

namespace PhotoLibrary.Server.Auth;

public static class AuthSetup
{
    /// <summary>
    /// Registers accounts (ASP.NET Core Identity), token login (JWT) and the "Auth" settings.
    /// Call this after <c>AddPhotoLibraryStorage</c>: the signing key lives in the data folder.
    /// </summary>
    public static IServiceCollection AddPhotoLibraryAuth(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<IValidateOptions<AuthOptions>, AuthOptionsValidator>();
        services.AddOptions<AuthOptions>()
            .Bind(configuration.GetSection(AuthOptions.SectionName))
            .ValidateOnStart();

        // The clock. Tests replace it with a fake clock to "travel in time".
        services.TryAddSingleton(TimeProvider.System);

        // AddIdentityCore, not AddIdentity: we want users, passwords and roles, but no login cookies.
        services.AddIdentityCore<AppUser>()
            .AddRoles<IdentityRole<Guid>>()
            .AddEntityFrameworkStores<PhotoLibraryDbContext>();
        services.AddOptions<IdentityOptions>().Configure<IOptions<AuthOptions>>((identity, auth) =>
        {
            // The only password rule is the length (decided in the plan).
            identity.Password.RequiredLength = auth.Value.MinPasswordLength;
            identity.Password.RequireDigit = false;
            identity.Password.RequireLowercase = false;
            identity.Password.RequireUppercase = false;
            identity.Password.RequireNonAlphanumeric = false;
            identity.Password.RequiredUniqueChars = 1;

            // Identity's own list has no space. Family names such as "Anna B" need one (task 4.6b, Q8). Nothing else is added;
            // the stricter rules for family names are in MemberNameRules.
            identity.User.AllowedUserNameCharacters += " ";

            identity.Lockout.AllowedForNewUsers = true;
            identity.Lockout.MaxFailedAccessAttempts = auth.Value.MaxFailedLogins;
            identity.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(auth.Value.LockoutMinutes);
        });

        services.AddSingleton<SigningKey>();
        services.AddHostedService<SigningKeyHostedService>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<SigningKey, TimeProvider>((jwt, signingKey, time) =>
            {
                jwt.MapInboundClaims = false; // keep the short claim names ("sub", "role") as they are
                jwt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = AuthClaims.Issuer,
                    ValidAudience = AuthClaims.Audience,
                    IssuerSigningKey = signingKey.SecurityKey,
                    ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = AuthClaims.UserName,
                    RoleClaimType = AuthClaims.Role,
                    // Check the expiry with our clock (TimeProvider), so tests can move time forward.
                    // No extra "clock skew" time: this server makes and checks its own tokens.
                    LifetimeValidator = (notBefore, expires, _, _) =>
                    {
                        var now = time.GetUtcNow().UtcDateTime;
                        return expires is not null && now < expires.Value && (notBefore is null || notBefore.Value <= now);
                    },
                };
            });
        services.AddAuthorization();

        services.AddSingleton<SetupLock>();
        services.AddScoped<SetupService>();
        services.AddScoped<TokenIssuer>();
        services.AddScoped<LoginService>();
        return services;
    }
}
