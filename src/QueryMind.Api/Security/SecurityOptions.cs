using System.Text;

namespace QueryMind.Api.Security;

public sealed class ApiClientOptions
{
    /// <summary>Client name, used as the authenticated identity and rate-limit partition.</summary>
    public string Name { get; set; } = string.Empty;

    public string Key { get; set; } = string.Empty;
}

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "querymind";

    public string Audience { get; set; } = "querymind-clients";

    /// <summary>HMAC-SHA256 signing key, at least 32 bytes.</summary>
    public string SigningKey { get; set; } = string.Empty;

    public int TokenLifetimeMinutes { get; set; } = 60;
}

/// <summary>API key and JWT settings (section <c>QueryMind:Security</c>).</summary>
public sealed class SecurityOptions
{
    public const string SectionName = "QueryMind:Security";

    public const int MinimumApiKeyLength = 16;

    public const int MinimumSigningKeyBytes = 32;

    public List<ApiClientOptions> ApiKeys { get; set; } = [];

    public JwtOptions Jwt { get; set; } = new();

    /// <summary>
    /// When true, <c>POST /api/v1/auth/demo</c> issues a JWT for the <see cref="DemoClientName"/> client without an API
    /// key (one-click sessions for local dashboards). Keep disabled on shared deployments.
    /// </summary>
    public bool DemoMode { get; set; }

    public const string DemoClientName = "demo";

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (ApiKeys.Count == 0)
        {
            errors.Add("At least one API key must be configured (QueryMind:Security:ApiKeys).");
        }

        foreach (ApiClientOptions client in ApiKeys)
        {
            if (string.IsNullOrWhiteSpace(client.Name))
            {
                errors.Add("Every API key needs a client name.");
            }

            if (client.Key is null || client.Key.Length < MinimumApiKeyLength)
            {
                errors.Add($"API key of client '{client.Name}' must be at least {MinimumApiKeyLength} characters.");
            }
        }

        if (ApiKeys.Select(k => k.Key).Distinct(StringComparer.Ordinal).Count() != ApiKeys.Count)
        {
            errors.Add("API keys must be unique.");
        }

        if (Encoding.UTF8.GetByteCount(Jwt.SigningKey ?? string.Empty) < MinimumSigningKeyBytes)
        {
            errors.Add($"QueryMind:Security:Jwt:SigningKey must be at least {MinimumSigningKeyBytes} bytes.");
        }

        if (string.IsNullOrWhiteSpace(Jwt.Issuer) || string.IsNullOrWhiteSpace(Jwt.Audience))
        {
            errors.Add("JWT issuer and audience must not be empty.");
        }

        if (Jwt.TokenLifetimeMinutes is < 1 or > 24 * 60)
        {
            errors.Add("JWT token lifetime must be between 1 minute and 24 hours.");
        }

        return errors;
    }
}
