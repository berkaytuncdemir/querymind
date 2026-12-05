# ADR 002: Index subsumption rule and multi-strategy selection (greedy + knapsack DP + local search)

**Status:** Accepted

## Context

Candidate generation deliberately produces overlapping indexes: `customers(email)` and `customers(email) INCLUDE (country, id, segment)`, or `orders(customer_id)` and `orders(customer_id, created_at DESC) INCLUDE (…)`. Building both members of such a pair only adds write and storage cost. Generating only the widest candidate is not enough, though: the narrow index can win when the covering one does not fit the budget or pays too much write penalty.

Selection is a budgeted, non-additive problem (see [ADR 001](001-write-penalty-and-hot-aware-cost-model.md)). A plain 0/1 knapsack assumes additive values. A plain greedy can be arbitrarily bad when one large, valuable index is crowded out by small ones.

## Decision

**Subsumption rule (`IndexCandidate.Subsumes`).** A subsumes B when all of the following hold:

- both are on the same relation
- B's key columns, with their sort directions, are a leading prefix of A's keys
- every column B stores, key and INCLUDE, is stored in A too

So `(a) INCLUDE (b)` and `(a, b)` both subsume `(a)`, while `(b, a)` subsumes neither. `IndexSelectionProblem` precomputes the conflict pairs. An *admissible* configuration never contains such a pair.

**Selection (`IndexSelectionEngine`).** Every registered `IIndexSelectionStrategy` runs. Each result is refined by `LocalSearchRefiner`, and the best result wins by net benefit, then smaller size, then strategy name.

- `GreedyIndexSelector` (`greedy-benefit-density`): adds the candidate with the highest marginal net benefit per byte, re-evaluated against the current set so substitutes and HOT effects are respected. It skips candidates that conflict with the set. The result is compared with the best single candidate, the classic ½-approximation fallback.
- `KnapsackIndexSelector` (`knapsack-dp`): an exact O(n·W) 0/1 knapsack on the *additive relaxation*. Item value is the candidate's stand-alone net benefit. Item weight is its size, discretized to `budget / 2048` units and rounded up, so the budget is never exceeded. Because the relaxation cannot express "not both", the DP result is made admissible with `IndexSelectionProblem.ResolveSubsumption`. That method repeatedly drops whichever member of a conflicting pair costs the true objective less to lose, then re-scores.
- `LocalSearchRefiner`: hill climbing (drop / add / 1-for-1 swap, at most 200 iterations) on the true, interaction-aware objective. It repairs subsumption first and never re-introduces a conflicting pair.

Rejected candidates are reported with a reason (`CandidateDecision`): budget, write penalty, no read gain, or *subsumed by …* (`RejectedRedundant`).

## Consequences

- On the 1M-order template, 3 of 15 candidates are selected (117.5 MB of a 256 MB budget). The plain `customers(email)` and `orders(customer_id)` are rejected as subsumed by their covering counterparts.
- The result is a local optimum, not a proven global one. Running two different start points (greedy and DP) through the same refiner lowers the risk of a poor optimum, but nothing proves the gap to the true optimum.
- Weight discretization makes the DP exact only for the relaxed, rounded problem. Rounding up keeps it on the safe side of the budget.
- New strategies plug in through `IIndexSelectionStrategy` in `DependencyInjection` and are compared automatically.
