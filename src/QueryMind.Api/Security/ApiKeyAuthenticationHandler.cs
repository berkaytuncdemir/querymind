using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using QueryMind.Api.Hubs;

namespace QueryMind.Api.Security;

/// <summary>
/// Authenticates <c>X-Api-Key</c> headers. For the SignalR hub (browsers cannot set WebSocket headers) the key may
/// also be passed as the <c>api_key</c> query parameter.
/// </summary>
public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string HeaderName = "X-Api-Key";

    public const string QueryParameter = "api_key";

    private readonly ApiKeyValidator _validator;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        ApiKeyValidator validator)
        : base(options, logger, encoder)
    {
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? key = Request.Headers[HeaderName].FirstOrDefault();
        if (string.IsNullOrEmpty(key) && Request.Path.StartsWithSegments(ProgressHub.Path, StringComparison.OrdinalIgnoreCase))
        {
            key = Request.Query[QueryParameter].FirstOrDefault();
        }

        if (string.IsNullOrEmpty(key))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        string? client = _validator.FindClient(key);
        if (client is null)
        {
            return Task.FromResult(AuthenticateResult.Fail("Invalid API key."));
        }

        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, client), new Claim(AuthSchemes.AuthMethodClaim, AuthSchemes.ApiKey)],
            AuthSchemes.ApiKey);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
