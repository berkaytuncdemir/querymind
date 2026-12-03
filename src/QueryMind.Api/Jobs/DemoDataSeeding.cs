using Microsoft.Extensions.Options;
using QueryMind.Application.Abstractions;
using QueryMind.Application.Seeding;

namespace QueryMind.Api.Jobs;

public sealed class SeederOptions
{
    public const string SectionName = "QueryMind:Seeder";

    /// <summary>Load the demo dataset at startup when the target database does not have it yet (docker compose turns this on).</summary>
    public bool SeedOnStartup { get; set; }

    public double Scale { get; set; } = 1;

    public bool IncludeShadow { get; set; } = true;

    public IReadOnlyList<string> Validate()
        => Scale is >= DemoDatasetSize.MinScale and <= DemoDatasetSize.MaxScale
            ? []
            : [$"Seeder:Scale must be between {DemoDatasetSize.MinScale} and {DemoDatasetSize.MaxScale}."];
}

/// <summary>Enqueues demo data seeding as a regular job, so its progress is visible over REST and SignalR.</summary>
public static class DemoDataSeeding
{
    public const string StartupRequester = "startup";

    public static JobSnapshot Enqueue(JobManager jobs, DemoSeedRequest request, string requestedBy)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        DemoDatasetSize.FromScale(request.Scale);
        return jobs.Enqueue(JobKind.DataSeed, requestedBy, async (services, progress, ct) =>
        {
            DemoSeedReport report = await services.GetRequiredService<IDemoDataSeeder>().SeedAsync(request, progress, ct).ConfigureAwait(false);
            return new JobResult(ReportKind.DataSeed, $"Demo dataset: {report.TotalRows:N0} rows, scale {report.Scale}", report);
        });
    }
}

/// <summary>Seeds an empty target database once at startup when <see cref="SeederOptions.SeedOnStartup"/> is set.</summary>
public sealed partial class StartupSeedingService : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);

    private const int MaxAttempts = 20;

    private readonly IOptions<SeederOptions> _options;
    private readonly IDemoDataSeeder _seeder;
    private readonly JobManager _jobs;
    private readonly ILogger<StartupSeedingService> _logger;

    public StartupSeedingService(IOptions<SeederOptions> options, IDemoDataSeeder seeder, JobManager jobs, ILogger<StartupSeedingService> logger)
    {
        _options = options;
        _seeder = seeder;
        _jobs = jobs;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        SeederOptions options = _options.Value;
        if (!options.SeedOnStartup)
        {
            return;
        }

        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                if (await _seeder.IsSeededAsync(stoppingToken).ConfigureAwait(false))
                {
                    LogAlreadySeeded(_logger);
                    return;
                }

                JobSnapshot job = DemoDataSeeding.Enqueue(_jobs, new DemoSeedRequest(options.Scale, Replace: true, options.IncludeShadow), DemoDataSeeding.StartupRequester);
                LogEnqueued(_logger, job.Id, options.Scale);
                return;
            }
            catch (DatabaseUnavailableException ex) when (attempt < MaxAttempts)
            {
                LogWaiting(_logger, attempt, ex.Message);
                await Task.Delay(RetryDelay, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Demo dataset already present on the target database; startup seeding skipped")]
    private static partial void LogAlreadySeeded(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Startup seeding enqueued as job {JobId} (scale {Scale})")]
    private static partial void LogEnqueued(ILogger logger, Guid jobId, double scale);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Startup seeding attempt {Attempt}: database not ready ({Reason})")]
    private static partial void LogWaiting(ILogger logger, int attempt, string reason);
}
