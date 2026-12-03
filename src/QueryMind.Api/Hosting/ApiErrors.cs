using Microsoft.AspNetCore.Diagnostics;
using QueryMind.Api.Jobs;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Parsing;
using QueryMind.Application.Plans;
using QueryMind.Application.Workloads;
using QueryMind.Domain.Common;

namespace QueryMind.Api.Hosting;

/// <summary>Maps domain and infrastructure exceptions to RFC 7807 problem responses.</summary>
public static class ApiErrors
{
    public static (int Status, string Title) Classify(Exception? error) => error switch
    {
        ExplainParseException or InvalidWorkloadException or SqlSyntaxException or DomainException or BadHttpRequestException
            => (StatusCodes.Status400BadRequest, "Invalid input"),
        QueryExecutionException => (StatusCodes.Status422UnprocessableEntity, "Statement rejected by PostgreSQL"),
        DatabaseUnavailableException => (StatusCodes.Status503ServiceUnavailable, "Database unavailable"),
        JobQueueFullException => (StatusCodes.Status503ServiceUnavailable, "Job queue full"),
        _ => (StatusCodes.Status500InternalServerError, "Server error"),
    };

    /// <summary>A message safe to show to clients: details for expected failures, a generic text otherwise.</summary>
    public static string Describe(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return Classify(error).Status == StatusCodes.Status500InternalServerError ? "An unexpected error occurred." : error.Message;
    }

    public static void UseQueryMindErrors(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
        {
            Exception? error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
            (int status, string title) = Classify(error);
            context.Response.StatusCode = status;
            if (error is JobQueueFullException)
            {
                context.Response.Headers.RetryAfter = "30";
            }

            await Results.Problem(
                detail: error is null ? null : Describe(error),
                statusCode: status,
                title: title).ExecuteAsync(context).ConfigureAwait(false);
        }));
    }
}
