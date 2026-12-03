using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace QueryMind.Api.Security;

/// <summary>Constant-time API key lookup (keys are compared as SHA-256 digests).</summary>
public sealed class ApiKeyValidator
{
    private readonly IReadOnlyList<(string Name, byte[] Digest)> _clients;

    public ApiKeyValidator(IOptions<SecurityOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _clients = options.Value.ApiKeys.Select(k => (k.Name, Hash(k.Key))).ToList();
    }

    /// <summary>Returns the client name owning <paramref name="apiKey"/>, or null.</summary>
    public string? FindClient(string? apiKey)
    {
        if (string.IsNullOrEmpty(apiKey))
        {
            return null;
        }

        byte[] digest = Hash(apiKey);
        string? match = null;
        foreach ((string name, byte[] expected) in _clients)
        {
            if (CryptographicOperations.FixedTimeEquals(digest, expected))
            {
                match = name;
            }
        }

        return match;
    }

    private static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
