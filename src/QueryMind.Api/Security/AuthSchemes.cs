namespace QueryMind.Api.Security;

public static class AuthSchemes
{
    /// <summary>Policy scheme that forwards to <see cref="Jwt"/> or <see cref="ApiKey"/> depending on the request.</summary>
    public const string Default = "QueryMind";

    public const string ApiKey = "ApiKey";

    public const string Jwt = "Bearer";

    public const string AuthMethodClaim = "qm_auth";
}
