using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace QueryMind.Api.Tests;

public sealed class DemoSessionTests : IClassFixture<DemoApiFactory>, IClassFixture<QueryMindApiFactory>
{
    private static readonly Uri Demo = new("/api/v1/auth/demo", UriKind.Relative);

    private static readonly Uri Jobs = new("/api/v1/jobs", UriKind.Relative);

    private readonly DemoApiFactory _demo;

    private readonly QueryMindApiFactory _production;

    public DemoSessionTests(DemoApiFactory demo, QueryMindApiFactory production)
    {
        _demo = demo;
        _production = production;
    }

    [Fact]
    public async Task Demo_mode_issues_a_working_token_without_credentials()
    {
        using HttpClient client = _demo.CreateClient();

        using HttpResponseMessage response = await client.PostAsync(Demo, content: null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument token = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string accessToken = token.RootElement.GetProperty("accessToken").GetString()!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using HttpResponseMessage jobs = await client.GetAsync(Jobs);
        Assert.Equal(HttpStatusCode.OK, jobs.StatusCode);
    }

    [Fact]
    public async Task Demo_endpoint_does_not_exist_outside_demo_mode()
    {
        using HttpClient client = _production.CreateClient();

        using HttpResponseMessage response = await client.PostAsync(Demo, content: null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Configured_web_origin_passes_cors_preflight()
    {
        using HttpClient client = _demo.CreateClient();
        using var preflight = new HttpRequestMessage(HttpMethod.Options, Jobs);
        preflight.Headers.Add("Origin", DemoApiFactory.WebOrigin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization,content-type");

        using HttpResponseMessage allowed = await client.SendAsync(preflight);

        Assert.Equal(DemoApiFactory.WebOrigin, Assert.Single(allowed.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Fact]
    public async Task Unknown_origins_get_no_cors_grant()
    {
        using HttpClient client = _demo.CreateClient();
        using var preflight = new HttpRequestMessage(HttpMethod.Options, Jobs);
        preflight.Headers.Add("Origin", "https://evil.example");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");

        using HttpResponseMessage denied = await client.SendAsync(preflight);

        Assert.False(denied.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
