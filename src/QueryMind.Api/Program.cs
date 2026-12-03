using QueryMind.Api.Hosting;
using QueryMind.Api.Hubs;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddQueryMindApi(builder.Configuration);

WebApplication app = builder.Build();
app.UseQueryMindErrors();
app.UseCors(ServiceRegistration.CorsPolicy);
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapControllers();
app.MapHub<ProgressHub>(ProgressHub.Path);
app.Run();

/// <summary>Entry point marker used by integration tests.</summary>
public partial class Program
{
}
