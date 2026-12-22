using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace soft_updater_api;

public static class AdminAuth
{
    public const string Policy = "UpdaterAdmin";
    private const string Cookie = "AdminSession";
    private const string Oidc = "Keycloak";
    private const string Role = "updater-admin";
    private const string Home = "/admin/index.html";

    public static void AddAdminAuth(this WebApplicationBuilder builder)
    {
        var config = builder.Configuration.GetSection("Keycloak");
        var authority = config["Authority"];
        var enabled = !string.IsNullOrWhiteSpace(authority);
        var origin = config["PublicOrigin"]?.TrimEnd('/') ?? "";
        var http = false;
        if (enabled)
        {
            var allowHttp = config.GetValue<bool>("AllowHttp");
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var url) ||
                url.GetLeftPart(UriPartial.Authority) != origin || url.UserInfo.Length != 0 ||
                (url.Scheme != "https" && (!allowHttp || url.Scheme != "http")))
                throw new InvalidOperationException(
                    "Keycloak:PublicOrigin must be an HTTPS origin without a path (HTTP requires Keycloak:AllowHttp=true)");
            http = url.Scheme == "http";
        }

        var cookieName = http ? "SoftUpdater-Http" : "__Host-SoftUpdater";
        var securePolicy = http ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        var auth = builder.Services.AddAuthentication(Cookie).AddCookie(Cookie, options =>
        {
            options.Cookie.Name = cookieName;
            options.Cookie.SecurePolicy = securePolicy;
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.ExpireTimeSpan = TimeSpan.FromHours(1);
            options.SlidingExpiration = false;
            options.Events.OnRedirectToLogin = ctx => Deny(ctx.Response, 401);
            options.Events.OnRedirectToAccessDenied = ctx => Deny(ctx.Response, 403);
        });

        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-CSRF-Token";
            options.Cookie.Name = cookieName + "-CSRF";
            options.Cookie.SecurePolicy = securePolicy;
        });

        builder.Services.AddAuthorization(options => options.AddPolicy(Policy, policy =>
            policy.RequireAuthenticatedUser().RequireAssertion(ctx => enabled && ctx.User.IsInRole(Role))));

        // Без настроек OIDC оставляем доступными только клиентский API и мониторинг.
        if (!enabled) return;
        if (!Uri.TryCreate(authority, UriKind.Absolute, out var issuer) || issuer.Scheme != "https" ||
            string.IsNullOrWhiteSpace(config["ClientId"]) || string.IsNullOrWhiteSpace(config["ClientSecret"]))
            throw new InvalidOperationException("Keycloak requires HTTPS Authority, ClientId and ClientSecret");

        if (config["TrustedProxy"] is { Length: > 0 } proxy)
        {
            var address = System.Net.IPAddress.Parse(proxy);
            builder.Services.Configure<ForwardedHeadersOptions>(options =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedProto;
                options.KnownProxies.Add(address);
            });
        }

        auth.AddOpenIdConnect(Oidc, options =>
        {
            options.SignInScheme = Cookie;
            options.Authority = authority.TrimEnd('/');
            options.ClientId = config["ClientId"];
            options.ClientSecret = config["ClientSecret"];
            options.ResponseType = OpenIdConnectResponseType.Code;
            if (http)
            {
                // Для SameSite=Lax возврат из Keycloak должен быть навигацией GET.
                options.ResponseMode = OpenIdConnectResponseMode.Query;
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SecurePolicy = securePolicy;
                options.NonceCookie.SecurePolicy = securePolicy;
            }
            options.UsePkce = true;
            options.SaveTokens = false;
            options.MapInboundClaims = false;
            options.TokenValidationParameters.RoleClaimType = "updater_roles";
            options.TokenValidationParameters.NameClaimType = "preferred_username";
            options.CallbackPath = "/auth/callback";
            options.SignedOutCallbackPath = "/auth/signed-out";
            options.RemoteSignOutPath = PathString.Empty;

            // За обратным прокси адрес контейнера отличается от публичного адреса.
            options.Events.OnRedirectToIdentityProvider = ctx =>
            {
                ctx.ProtocolMessage.RedirectUri = origin + options.CallbackPath;
                return Task.CompletedTask;
            };
            options.Events.OnRedirectToIdentityProviderForSignOut = ctx =>
            {
                ctx.ProtocolMessage.ClientId = options.ClientId;
                ctx.ProtocolMessage.PostLogoutRedirectUri = origin + options.SignedOutCallbackPath;
                return Task.CompletedTask;
            };
            options.Events.OnRemoteFailure = ctx =>
            {
                ctx.HandleResponse();
                ctx.Response.Redirect(Home + "?login=failed");
                return Task.CompletedTask;
            };
        });
    }

    private static Task Deny(HttpResponse response, int status)
    {
        response.StatusCode = status;
        return Task.CompletedTask;
    }

    public static void MapAdminAuth(this WebApplication app)
    {
        var group = app.MapGroup("/auth").ExcludeFromDescription();
        var enabled = !string.IsNullOrWhiteSpace(app.Configuration["Keycloak:Authority"]);
        group.MapGet("/login", () => enabled
            ? Results.Challenge(new AuthenticationProperties { RedirectUri = Home }, [Oidc])
            : Results.StatusCode(503));

        group.MapGet("/session", (HttpContext http, IAntiforgery csrf) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var authenticated = enabled && http.User.Identity?.IsAuthenticated == true;
            return Results.Ok(new
            {
                enabled,
                authenticated,
                admin = authenticated && http.User.IsInRole(Role),
                token = authenticated ? csrf.GetAndStoreTokens(http).RequestToken : null
            });
        });

        group.MapPost("/logout", async (HttpContext http, IAntiforgery csrf) =>
        {
            if (!enabled || !await csrf.IsRequestValidAsync(http)) return Results.StatusCode(403);
            return Results.SignOut(new AuthenticationProperties { RedirectUri = Home }, [Cookie, Oidc]);
        }).RequireAuthorization();
    }
}
