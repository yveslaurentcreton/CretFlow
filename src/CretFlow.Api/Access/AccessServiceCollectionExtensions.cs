using CretFlow.Api.Data;
using FluentValidation;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace CretFlow.Api.Access;

internal static class AccessServiceCollectionExtensions
{
    public const string SessionCookieName = "CretFlow.Session";
    public const string AntiforgeryCookieName = "CretFlow.Antiforgery";
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(14);
    public static readonly TimeSpan LockoutDuration = TimeSpan.FromMinutes(15);
    public const int FailedSignInsBeforeLockout = 10;

    public static IServiceCollection AddAccess(this IServiceCollection services)
    {
        services.AddIdentityCore<OwnerUser>(ConfigureIdentity)
            .AddUserManager<OwnerUserManager>()
            .AddSignInManager()
            .AddClaimsPrincipalFactory<OwnerClaimsPrincipalFactory>()
            .AddEntityFrameworkStores<CretFlowDbContext>();

        services.AddAuthentication(IdentityConstants.ApplicationScheme).AddIdentityCookies();
        services.AddOptions<CookieAuthenticationOptions>(IdentityConstants.ApplicationScheme)
            .Configure<IOptions<CretFlowOptions>, TimeProvider>(ConfigureSessionCookie);

        // Checked on every request, so a password change ends the other sessions at their next request.
        services.AddOptions<SecurityStampValidatorOptions>()
            .Configure<TimeProvider>((validator, timeProvider) =>
            {
                validator.ValidationInterval = TimeSpan.Zero;
                validator.TimeProvider = timeProvider;
            });

        // Everything requires the signed-in owner unless its endpoint allows anonymous access.
        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

        services.AddAntiforgery();
        services.AddOptions<AntiforgeryOptions>()
            .Configure(antiforgery =>
            {
                antiforgery.HeaderName = AntiforgeryTokens.HeaderName;
                antiforgery.Cookie.Name = AntiforgeryCookieName;
                // Always would throw on a plain HTTP request, which an untrusted proxy in front of HTTPS still makes.
                antiforgery.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            });
        services.AddSingleton<AntiforgeryTokens>();
        services.AddRateLimiter(rateLimiter => rateLimiter.AddSignInPolicy());

        services.AddSingleton<OwnerAccountGate>();
        services.AddSingleton<SetupCode>();
        // After the database start (AddData), so the owner can be looked up.
        services.AddHostedService<SetupCodeAnnouncement>();
        services.AddScoped<GetSetupStatus>();
        services.AddScoped<SetUpOwner>();
        services.AddScoped<SignIn>();
        services.AddScoped<SignOut>();
        services.AddScoped<ChangePassword>();
        services.AddScoped<ResetPasswordCommand>();
        services.AddSingleton<IValidator<SetUpOwnerRequest>, SetUpOwnerRequestValidator>();
        services.AddSingleton<IValidator<SignInRequest>, SignInRequestValidator>();
        services.AddSingleton<IValidator<ChangePasswordRequest>, ChangePasswordRequestValidator>();
        return services;
    }

    private static void ConfigureIdentity(IdentityOptions identity)
    {
        identity.Password.RequiredLength = OwnerUser.PasswordMinimumLength;
        identity.Password.RequiredUniqueChars = 1;
        identity.Password.RequireDigit = false;
        identity.Password.RequireLowercase = false;
        identity.Password.RequireUppercase = false;
        identity.Password.RequireNonAlphanumeric = false;
        identity.Lockout.AllowedForNewUsers = true;
        identity.Lockout.MaxFailedAccessAttempts = FailedSignInsBeforeLockout;
        identity.Lockout.DefaultLockoutTimeSpan = LockoutDuration;
    }

    private static void ConfigureSessionCookie(CookieAuthenticationOptions cookie, IOptions<CretFlowOptions> options, TimeProvider timeProvider)
    {
        cookie.Cookie.Name = SessionCookieName;
        cookie.Cookie.HttpOnly = true;
        cookie.Cookie.SameSite = SameSiteMode.Lax;
        cookie.Cookie.SecurePolicy = SecurePolicy(options.Value);
        cookie.ExpireTimeSpan = SessionLifetime;
        cookie.SlidingExpiration = true;
        cookie.TimeProvider = timeProvider;

        // An API answers with a status code; the frontend shows the sign-in screen itself.
        cookie.Events.OnRedirectToLogin = context => Answer(context.Response, StatusCodes.Status401Unauthorized);
        cookie.Events.OnRedirectToAccessDenied = context => Answer(context.Response, StatusCodes.Status403Forbidden);
    }

    private static Task Answer(HttpResponse response, int statusCode)
    {
        response.StatusCode = statusCode;
        return Task.CompletedTask;
    }

    private static CookieSecurePolicy SecurePolicy(CretFlowOptions options) =>
        options.IsHttps() ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
}
