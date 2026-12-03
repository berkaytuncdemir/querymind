using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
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

    public AuthController(ApiKeyValidator keys, JwtTokenService tokens)
    {
        _keys = keys;
        _tokens = tokens;
    }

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
