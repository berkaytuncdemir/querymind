using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Diagnostics;
using QueryMind.Api.Endpoints;
using QueryMind.Application;
using QueryMind.Application.Parsing;
using QueryMind.Application.Plans;
using QueryMind.Application.Workloads;
using QueryMind.Domain.Common;
using QueryMind.Infrastructure;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
    options.SerializerOptions.NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals;
});
builder.Services.AddProblemDetails();
builder.Services.AddQueryMindApplication();
builder.Services.AddQueryMindInfrastructure(options => builder.Configuration.GetSection(DatabaseOptions.SectionName).Bind(options));

WebApplication app = builder.Build();
app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    Exception? error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    bool clientError = error is ExplainParseException or InvalidWorkloadException or SqlSyntaxException or DomainException or BadHttpRequestException;
    int status = clientError ? StatusCodes.Status400BadRequest : StatusCodes.Status500InternalServerError;
    context.Response.StatusCode = status;
    await Results.Problem(
        detail: clientError ? error!.Message : "An unexpected error occurred.",
        statusCode: status,
        title: clientError ? "Invalid input" : "Server error").ExecuteAsync(context).ConfigureAwait(false);
}));

app.MapQueryMindEndpoints();
app.Run();

/// <summary>Entry point marker used by integration tests.</summary>
public partial class Program
{
}
