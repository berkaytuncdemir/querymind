using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using QueryMind.Api.Hubs;
using QueryMind.Api.Jobs;
using QueryMind.Api.Security;
using QueryMind.Application;
using QueryMind.Infrastructure;
using QueryMind.Infrastructure.Ai;
using QueryMind.Infrastructure.Benchmarking;

namespace QueryMind.Api.Hosting;

public static class ServiceRegistration
{
    public const string CorsPolicy = "querymind-web";

    /// <summary>Origins allowed to call the API from a browser (e.g. the Vite dev server); empty disables CORS.</summary>
    public const string CorsSection = "QueryMind:Cors:AllowedOrigins";

    public static IServiceCollection AddQueryMindApi(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddSingleton(TimeProvider.System);
        services.AddProblemDetails();
        services.AddControllers().AddJsonOptions(o => ApiJson.Configure(o.JsonSerializerOptions));
        services.AddSignalR().AddJsonProtocol(o => ApiJson.Configure(o.PayloadSerializerOptions));

        services.AddQueryMindApplication();
        services.AddQueryMindInfrastructure(
            o => configuration.GetSection(DatabaseOptions.SectionName).Bind(o),
            o => configuration.GetSection(AiOptions.SectionName).Bind(o),
            o => configuration.GetSection(ShadowBenchmarkOptions.SectionName).Bind(o));

        Bind<SecurityOptions>(services, configuration, SecurityOptions.SectionName, o => o.Validate());
        Bind<RateLimitOptions>(services, configuration, RateLimitOptions.SectionName, o => o.Validate());
        Bind<JobOptions>(services, configuration, JobOptions.SectionName, o => o.Validate());
        Bind<SeederOptions>(services, configuration, SeederOptions.SectionName, o => o.Validate());

        services.AddSingleton<JobManager>();
        services.AddHostedService<JobWorker>();
        services.AddHostedService<StartupSeedingService>();
        services.AddSingleton<ApiKeyValidator>();
        services.AddSingleton<JwtTokenService>();
        services.AddQueryMindAuthentication();
        services.AddCors(options =>
        {
            string[] origins = configuration.GetSection(CorsSection).Get<string[]>() ?? [];
            options.AddPolicy(CorsPolicy, policy =>
            {
                if (origins.Length > 0)
                {
                    // SignalR negotiation sends credentials, which requires explicit origins.
                    policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
                }
            });
        });
        services.AddQueryMindRateLimiting();
        return services;
    }

    private static void AddQueryMindAuthentication(this IServiceCollection services)
    {
        services
            .AddAuthentication(AuthSchemes.Default)
            .AddPolicyScheme(AuthSchemes.Default, "API key or JWT", options =>
            {
                options.ForwardDefaultSelector = context =>
                {
                    string? authorization = context.Request.Headers.Authorization.FirstOrDefault();
                    bool bearer = authorization?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true
                        || (context.Request.Path.StartsWithSegments(ProgressHub.Path, StringComparison.OrdinalIgnoreCase)
                            && context.Request.Query.ContainsKey("access_token"));
                    return bearer ? AuthSchemes.Jwt : AuthSchemes.ApiKey;
                };
            })
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(AuthSchemes.ApiKey, _ => { })
            .AddJwtBearer(AuthSchemes.Jwt, options =>
            {
                options.MapInboundClaims = false;
                options.Events = new JwtBearerEvents
                {
                    // Browsers cannot send headers on WebSocket upgrades: SignalR passes the token in the query string.
                    OnMessageReceived = context =>
                    {
                        string? token = context.Request.Query["access_token"];
                        if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments(ProgressHub.Path, StringComparison.OrdinalIgnoreCase))
                        {
                            context.Token = token;
                        }

                        return Task.CompletedTask;
                    },
                };
            });

        services.AddOptions<JwtBearerOptions>(AuthSchemes.Jwt).Configure<IOptions<SecurityOptions>>((options, security) =>
        {
            JwtOptions jwt = security.Value.Jwt;
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = jwt.Issuer,
                ValidAudience = jwt.Audience,
                IssuerSigningKey = JwtTokenService.CreateSigningKey(jwt),
                ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                NameClaimType = JwtRegisteredClaimNames.Sub,
                ClockSkew = TimeSpan.FromSeconds(30),
            };
        });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder(AuthSchemes.Default).RequireAuthenticatedUser().Build());
    }

    private static void Bind<TOptions>(IServiceCollection services, IConfiguration configuration, string section, Func<TOptions, IReadOnlyList<string>> validate)
        where TOptions : class
        => services.AddOptions<TOptions>()
            .Bind(configuration.GetSection(section))
            .Validate(o => validate(o).Count == 0, $"Invalid {section} configuration: " + section)
            .ValidateOnStart();
}
