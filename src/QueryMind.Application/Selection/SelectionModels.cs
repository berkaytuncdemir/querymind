using QueryMind.Domain.Common;

namespace QueryMind.Application.Selection;

public enum SelectionAction
{
    Added,
    Removed,
    Swapped,
}

/// <summary>One decision of a selection algorithm, kept for explainability.</summary>
/// <param name="Step">1-based step number.</param>
/// <param name="Action">What happened.</param>
/// <param name="CandidateIndex">Candidate added (or removed).</param>
/// <param name="ReplacedCandidateIndex">For swaps, the candidate taken out.</param>
/// <param name="MarginalNetBenefit">Change of the objective caused by this step.</param>
/// <param name="NetBenefitAfter">Objective after the step.</param>
/// <param name="SizeBytesAfter">Storage used after the step.</param>
/// <param name="Phase">Algorithm phase that produced the step.</param>
public sealed record SelectionStep(
    int Step,
    SelectionAction Action,
    int CandidateIndex,
    int? ReplacedCandidateIndex,
    double MarginalNetBenefit,
    double NetBenefitAfter,
    long SizeBytesAfter,
    string Phase);

/// <summary>Input of a selection algorithm.</summary>
public sealed class IndexSelectionProblem
{
    public IndexSelectionProblem(WorkloadCostModel model, long storageBudgetBytes)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        if (storageBudgetBytes < 0)
        {
            throw new DomainException("Storage budget must not be negative.");
        }

        StorageBudgetBytes = storageBudgetBytes;
    }

    public WorkloadCostModel Model { get; }

    public long StorageBudgetBytes { get; }
}

/// <summary>Output of one selection algorithm.</summary>
public sealed record SelectionResult(string Strategy, ConfigurationEvaluation Evaluation, IReadOnlyList<SelectionStep> Steps);

/// <summary>A strategy that picks an index configuration under a storage budget.</summary>
public interface IIndexSelectionStrategy
{
    string Name { get; }

    SelectionResult Solve(IndexSelectionProblem problem);
}
