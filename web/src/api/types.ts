/** Wire types of the QueryMind API (camelCase JSON, enums as strings). */

export type FindingSeverity = 'Info' | 'Warning' | 'Critical';

export interface PlanFinding {
  queryId: string | null;
  nodeId: number;
  code: string;
  severity: FindingSeverity;
  message: string;
}

export interface IssuedToken {
  accessToken: string;
  tokenType: string;
  expiresAt: string;
}

export interface WorkloadQuery {
  id: string;
  sql: string;
  frequency: number;
}

export interface IndexKey {
  column: string;
  descending: boolean;
}

export interface IndexShape {
  table: string;
  keyColumns: IndexKey[];
  includeColumns: string[];
}

export type CandidateDecision =
  | 'Selected'
  | 'RejectedWritePenalty'
  | 'RejectedNoReadGain'
  | 'RejectedBudget'
  | 'RejectedRedundant';

export interface CandidateScore {
  index: string;
  definition: string;
  table: string;
  createIndexSql: string;
  origins: string;
  sourceQueryIds: string[];
  decision: CandidateDecision;
  /** Name of the selected index that subsumes this candidate, if any. */
  subsumedBy: string | null;
  sizeBytes: number;
  readGain: number;
  writePenalty: number;
  netBenefit: number;
  netBenefitPerMegabyte: number;
  selected: boolean;
}

export interface Recommendation {
  index: string;
  definition: string;
  table: string;
  shape: IndexShape;
  createIndexSql: string;
  hypotheticalIndexSql: string;
  estimatedSizeBytes: number;
  marginalNetBenefit: number;
  origins: string;
  sourceQueryIds: string[];
}

export interface QueryEffect {
  queryId: string;
  kind: 'Select' | 'Insert' | 'Update' | 'Delete';
  frequency: number;
  baselineCost: number;
  newCost: number;
  readGain: number;
  writePenalty: number;
  improvementPercent: number;
}

export interface AdvisorReport {
  baselineWorkloadCost: number;
  optimizedWorkloadCost: number;
  improvementPercent: number;
  readGain: number;
  writePenalty: number;
  recommendations: Recommendation[];
  candidates: CandidateScore[];
  winningStrategy: string;
  queries: QueryEffect[];
  findings: PlanFinding[];
}

export interface WhatIfQuery {
  queryId: string;
  frequency: number;
  baselineCost: number;
  hypotheticalCost: number;
  costReduction: number;
  improvementPercent: number;
  usedIndexes: string[];
  usedGenericPlan: boolean;
  baselinePlanJson: string;
  hypotheticalPlanJson: string;
}

export interface WhatIfIndex {
  definition: string;
  createIndexSql: string;
  hypotheticalName: string;
  estimatedSizeBytes: number;
  usedByPlanner: boolean;
  usedByQueryIds: string[];
  isolatedWeightedCostReduction: number;
}

export interface WhatIfReport {
  hypoPgVersion: string;
  baselineWorkloadCost: number;
  hypotheticalWorkloadCost: number;
  improvementPercent: number;
  totalHypotheticalSizeBytes: number;
  remainingHypotheticalIndexes: number;
  durationMs: number;
  queries: WhatIfQuery[];
  indexes: WhatIfIndex[];
}

export interface LiveAdvisorResponse {
  advisor: AdvisorReport;
  verification: WhatIfReport | null;
  tables: { table: string; rowCount: number; pageCount: number; allVisibleFraction: number }[];
}

export interface Measurement {
  medianExecutionMs: number;
  minExecutionMs: number;
  maxExecutionMs: number;
  medianPlanningMs: number;
  sharedHitBlocks: number;
  sharedReadBlocks: number;
  sharedHitRatio: number;
  plannerTotalCost: number;
  indexesUsed: string[];
  planJson: string;
}

export interface BenchmarkQuery {
  queryId: string;
  frequency: number;
  isWrite: boolean;
  improvementPercent: number;
  speedup: number | null;
  blocksSaved: number;
  before: Measurement;
  after: Measurement;
}

export interface BuiltIndex {
  definition: string;
  createIndexSql: string;
  indexName: string;
  sizeBytes: number;
  buildTimeMs: number;
  preExisting: boolean;
  dropped: boolean;
}

export interface BenchmarkReport {
  whatIf: WhatIfReport | null;
  advisor: AdvisorReport | null;
  shadowDatabase: string;
  iterations: number;
  warmupIterations: number;
  weightedBeforeMs: number;
  weightedAfterMs: number;
  improvementPercent: number;
  totalIndexSizeBytes: number;
  allCreatedIndexesDropped: boolean;
  durationMs: number;
  queries: BenchmarkQuery[];
  indexes: BuiltIndex[];
}

export interface StoredReportEnvelope<T> {
  id: string;
  kind: string;
  createdAt: string;
  report: T;
}

export type JobState = 'Queued' | 'Running' | 'Succeeded' | 'Failed' | 'Cancelled';

export interface JobSnapshot {
  id: string;
  kind: 'WhatIfSimulation' | 'ShadowBenchmark' | 'DataSeed';
  state: JobState;
  percent: number;
  stage: string;
  message: string;
  requestedBy: string;
  createdAt: string;
  startedAt: string | null;
  completedAt: string | null;
  error: string | null;
  reportId: string | null;
  isFinished: boolean;
}

export interface RootCause {
  code: string;
  nodeId: number | null;
  severity: FindingSeverity;
  title: string;
  explanation: string;
  recommendation: string;
}

export interface QueryRewrite {
  title: string;
  sql: string;
  rationale: string;
  isDdl: boolean;
}

export interface PlanExplanation {
  provider: string;
  isAiGenerated: boolean;
  summary: string;
  rootCauses: RootCause[];
  rewrites: QueryRewrite[];
  findings: PlanFinding[];
  fallbackReason: string | null;
}

export interface DatabaseStatus {
  role: string;
  configured: boolean;
  reachable: boolean;
  database: string | null;
  serverVersion: string | null;
  hypoPgVersion: string | null;
  error: string | null;
}

export interface SeedStatus {
  seeded: boolean;
  tables: string[];
}

export interface SeededDatabase {
  role: string;
  database: string;
  tables: { table: string; rows: number }[];
  copyMs: number;
  totalMs: number;
  totalRows: number;
}

export interface DemoSeedReport {
  scale: number;
  randomSeed: number;
  databases: SeededDatabase[];
  durationMs: number;
  totalRows: number;
  rowsPerSecond: number;
}
