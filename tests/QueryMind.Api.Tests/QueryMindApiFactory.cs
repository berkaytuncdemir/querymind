using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace QueryMind.Api.Tests;

/// <summary>API host without databases (connection strings empty), with known credentials and configurable limits.</summary>
public class QueryMindApiFactory : WebApplicationFactory<Program>
{
    public const string ApiKey = "test-client-api-key-000000000001";

    public const string ClientName = "test-client";

    public const string SigningKey = "test-signing-key-for-querymind-unit-tests-000001";

    protected virtual int PermitsPerMinute => 10_000;

    protected virtual int HeavyPermitsPerMinute => 10_000;

    public HttpClient CreateAuthenticatedClient()
    {
        HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);
        return client;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.UseEnvironment("Testing");
        builder.UseSetting("QueryMind:Database:HistoryDatabasePath", Path.Combine(Path.GetTempPath(), $"qm-api-tests-{Guid.NewGuid():N}.db"));
        builder.UseSetting("QueryMind:Security:ApiKeys:0:Name", ClientName);
        builder.UseSetting("QueryMind:Security:ApiKeys:0:Key", ApiKey);
        builder.UseSetting("QueryMind:Security:Jwt:SigningKey", SigningKey);
        builder.UseSetting("QueryMind:RateLimiting:PermitsPerMinute", PermitsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("QueryMind:RateLimiting:HeavyPermitsPerMinute", HeavyPermitsPerMinute.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.UseSetting("QueryMind:Ai:Provider", "RuleBased");
    }
}

/// <summary>Same host with a tiny rate limit budget.</summary>
public sealed class RateLimitedApiFactory : QueryMindApiFactory
{
    public const int Limit = 3;

    protected override int PermitsPerMinute => Limit;

    protected override int HeavyPermitsPerMinute => 1;
}

/// <summary>Same host with demo sessions and a browser origin enabled, as in Development.</summary>
public sealed class DemoApiFactory : QueryMindApiFactory
{
    public const string WebOrigin = "http://localhost:5173";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("QueryMind:Security:DemoMode", "true");
        builder.UseSetting("QueryMind:Cors:AllowedOrigins:0", WebOrigin);
    }
}
