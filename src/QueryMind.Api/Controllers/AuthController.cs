using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using QueryMind.Api.Contracts;
using QueryMind.Api.Hosting;
using QueryMind.Api.Security;

namespace QueryMind.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController : ControllerBase
{
    private readonly ApiKeyValidator _keys;
    private readonly JwtTokenService _tokens;
    private readonly SecurityOptions _security;

    public AuthController(ApiKeyValidator keys, JwtTokenService tokens, IOptions<SecurityOptions> security)
    {
        _keys = keys;
        _tokens = tokens;
        _security = security.Value;
    }

    /// <summary>One-click demo session (only when QueryMind:Security:DemoMode is enabled).</summary>
    [HttpPost("demo")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingSetup.TokenPolicy)]
    [ProducesResponseType<IssuedToken>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<IssuedToken> Demo()
        => _security.DemoMode
            ? Ok(_tokens.Issue(SecurityOptions.DemoClientName))
            : Problem(detail: "Demo sessions are disabled on this server.", statusCode: StatusCodes.Status404NotFound, title: "Not found");

    /// <summary>Exchanges an API key for a short-lived JWT (useful for browsers and the SignalR hub).</summary>
    [HttpPost("token")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitingSetup.TokenPolicy)]
    [ProducesResponseType<IssuedToken>(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public ActionResult<IssuedToken> Token(TokenRequest request)
    {
        string? client = _keys.FindClient(request?.ApiKey);
        if (client is null)
        {
            return Problem(detail: "Invalid API key.", statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized");
        }

        return Ok(_tokens.Issue(client));
    }
}
