namespace QueryMind.Application.Abstractions;

/// <summary>A progress snapshot of a long-running operation (HypoPG simulation, shadow benchmark).</summary>
/// <param name="Percent">Completion in [0, 100].</param>
/// <param name="Stage">Machine-readable stage name, e.g. <c>baseline</c> or <c>build-indexes</c>.</param>
/// <param name="Message">Human-readable description of the current step.</param>
public sealed record OperationProgress(double Percent, string Stage, string Message)
{
    public static OperationProgress Create(double percent, string stage, string message)
        => new(Math.Round(Math.Clamp(percent, 0, 100), 2), stage, message);
}

/// <summary>Maps the progress of a sub-range of work onto the overall [0, 100] scale.</summary>
public sealed class ProgressScope
{
    private readonly IProgress<OperationProgress>? _progress;
    private readonly double _start;
    private readonly double _end;

    public ProgressScope(IProgress<OperationProgress>? progress, double start, double end)
    {
        if (start < 0 || end > 100 || end < start)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "Progress scope must satisfy 0 <= start <= end <= 100.");
        }

        _progress = progress;
        _start = start;
        _end = end;
    }

    /// <summary>Reports <paramref name="completed"/> of <paramref name="total"/> steps of this scope.</summary>
    public void Report(int completed, int total, string stage, string message)
    {
        double fraction = total <= 0 ? 1 : Math.Clamp((double)completed / total, 0, 1);
        _progress?.Report(OperationProgress.Create(_start + ((_end - _start) * fraction), stage, message));
    }
}

/// <summary>Re-maps a nested operation's 0–100 progress into the [start, end] range of its parent.</summary>
public sealed class ProgressRange : IProgress<OperationProgress>
{
    private readonly IProgress<OperationProgress>? _parent;
    private readonly double _start;
    private readonly double _end;

    public ProgressRange(IProgress<OperationProgress>? parent, double start, double end)
    {
        if (start < 0 || end > 100 || end < start)
        {
            throw new ArgumentOutOfRangeException(nameof(start), "Progress range must satisfy 0 <= start <= end <= 100.");
        }

        _parent = parent;
        _start = start;
        _end = end;
    }

    public void Report(OperationProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        _parent?.Report(OperationProgress.Create(_start + ((_end - _start) * value.Percent / 100), value.Stage, value.Message));
    }
}
