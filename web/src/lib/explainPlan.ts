/** Client-side model of a PostgreSQL EXPLAIN (FORMAT JSON) plan tree. */

export interface PlanTreeNode {
  id: string;
  depth: number;
  nodeType: string;
  relation: string | null;
  alias: string | null;
  indexName: string | null;
  joinType: string | null;
  startupCost: number;
  totalCost: number;
  planRows: number;
  actualRows: number | null;
  actualLoops: number | null;
  /** Inclusive time of the node over all loops, in ms. */
  inclusiveTimeMs: number | null;
  /** Time spent in the node itself (inclusive minus children), in ms. */
  exclusiveTimeMs: number | null;
  /** max(est, actual) / min(est, actual) per loop; null when not analysed. */
  estimateError: number | null;
  sharedHit: number;
  sharedRead: number;
  condition: string | null;
  filter: string | null;
  rowsRemovedByFilter: number;
  sortKeys: string[];
  sortSpilled: boolean;
  hashBatches: number | null;
  children: PlanTreeNode[];
}

export interface ParsedPlan {
  root: PlanTreeNode;
  nodes: PlanTreeNode[];
  planningTimeMs: number | null;
  executionTimeMs: number | null;
  isAnalyzed: boolean;
}

export type EstimateSeverity = 'ok' | 'warning' | 'critical';

/** Matches the server's PlanBottleneckDetector thresholds (10x warning, 100x critical, 100+ rows). */
export function estimateSeverity(node: PlanTreeNode): EstimateSeverity {
  if (node.estimateError === null || node.actualRows === null) {
    return 'ok';
  }

  if (Math.max(node.planRows, node.actualRows) < 100) {
    return 'ok';
  }

  if (node.estimateError >= 100) {
    return 'critical';
  }

  return node.estimateError >= 10 ? 'warning' : 'ok';
}

type JsonObject = Record<string, unknown>;

function isObject(value: unknown): value is JsonObject {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function num(node: JsonObject, key: string): number | null {
  const value = node[key];
  return typeof value === 'number' && Number.isFinite(value) ? value : null;
}

function str(node: JsonObject, key: string): string | null {
  const value = node[key];
  return typeof value === 'string' ? value : null;
}

function strings(node: JsonObject, key: string): string[] {
  const value = node[key];
  return Array.isArray(value) ? value.filter((v): v is string => typeof v === 'string') : [];
}

/** Accepts raw EXPLAIN output: `[{"Plan": …}]`, `{"Plan": …}`, or a JSON string of either. */
export function parseExplain(input: unknown): ParsedPlan {
  const document: unknown = typeof input === 'string' ? JSON.parse(input) : input;
  const top: unknown = Array.isArray(document) ? document[0] : document;
  if (!isObject(top) || !isObject(top.Plan)) {
    throw new Error('Not an EXPLAIN (FORMAT JSON) document: missing "Plan".');
  }

  const nodes: PlanTreeNode[] = [];
  const root = build(top.Plan, 0, nodes, '0', false);
  return {
    root,
    nodes,
    planningTimeMs: num(top, 'Planning Time'),
    executionTimeMs: num(top, 'Execution Time'),
    isAnalyzed: root.actualLoops !== null,
  };
}

function build(raw: JsonObject, depth: number, nodes: PlanTreeNode[], id: string, underGather: boolean): PlanTreeNode {
  const actualLoops = num(raw, 'Actual Loops');
  const actualRowsPerLoop = num(raw, 'Actual Rows');
  const actualTotal = num(raw, 'Actual Total Time');
  const executed = actualLoops !== null && actualLoops > 0;
  const loops = executed ? actualLoops : 1;
  // Below a Gather, the loops are the leader and workers running concurrently: wall time is the per-loop average,
  // not the sum. Elsewhere (e.g. the inner side of a nested loop) loops run one after another.
  const inclusive = executed && actualTotal !== null ? actualTotal * (underGather ? 1 : loops) : null;
  const planRows = num(raw, 'Plan Rows') ?? 0;

  const node: PlanTreeNode = {
    id,
    depth,
    nodeType: str(raw, 'Node Type') ?? 'Unknown',
    relation: str(raw, 'Relation Name'),
    alias: str(raw, 'Alias'),
    indexName: str(raw, 'Index Name'),
    joinType: str(raw, 'Join Type'),
    startupCost: num(raw, 'Startup Cost') ?? 0,
    totalCost: num(raw, 'Total Cost') ?? 0,
    planRows,
    actualRows: actualRowsPerLoop,
    actualLoops,
    inclusiveTimeMs: inclusive,
    exclusiveTimeMs: null,
    estimateError: executed && actualRowsPerLoop !== null ? ratio(planRows, actualRowsPerLoop) : null,
    sharedHit: num(raw, 'Shared Hit Blocks') ?? 0,
    sharedRead: num(raw, 'Shared Read Blocks') ?? 0,
    condition: str(raw, 'Index Cond') ?? str(raw, 'Hash Cond') ?? str(raw, 'Merge Cond') ?? str(raw, 'Recheck Cond'),
    filter: str(raw, 'Filter') ?? str(raw, 'Join Filter'),
    rowsRemovedByFilter: num(raw, 'Rows Removed by Filter') ?? 0,
    sortKeys: strings(raw, 'Sort Key'),
    sortSpilled: str(raw, 'Sort Space Type') === 'Disk',
    hashBatches: num(raw, 'Hash Batches'),
    children: [],
  };
  nodes.push(node);

  const children = Array.isArray(raw.Plans) ? raw.Plans.filter(isObject) : [];
  const gathers = node.nodeType === 'Gather' || node.nodeType === 'Gather Merge';
  node.children = children.map((child, index) => build(child, depth + 1, nodes, `${id}.${index}`, underGather || gathers));
  if (inclusive !== null) {
    // Parallel workers overlap with their parent, so the subtraction is clamped at zero.
    const childTime = node.children.reduce((sum, child) => sum + (child.inclusiveTimeMs ?? 0), 0);
    node.exclusiveTimeMs = Math.max(0, inclusive - childTime);
  }

  return node;
}

function ratio(estimated: number, actual: number): number {
  const a = Math.max(estimated, 1);
  const b = Math.max(actual, 1);
  return Math.max(a, b) / Math.min(a, b);
}

/** Short operator label, e.g. "Index Scan using idx on orders o". */
export function nodeLabel(node: PlanTreeNode): string {
  const parts = [node.nodeType];
  if (node.joinType && node.nodeType.includes('Join')) {
    parts[0] = `${node.joinType} ${node.nodeType}`;
  }

  if (node.indexName) {
    parts.push(`using ${node.indexName}`);
  }

  if (node.relation) {
    parts.push(`on ${node.relation}${node.alias && node.alias !== node.relation ? ` ${node.alias}` : ''}`);
  }

  return parts.join(' ');
}

export type OperatorFamily = 'scan-seq' | 'scan-index' | 'join' | 'sort' | 'aggregate' | 'modify' | 'other';

export function operatorFamily(nodeType: string): OperatorFamily {
  if (nodeType === 'Seq Scan' || nodeType === 'Parallel Seq Scan') {
    return 'scan-seq';
  }

  if (nodeType.includes('Index') || nodeType.startsWith('Bitmap')) {
    return 'scan-index';
  }

  if (nodeType.includes('Join') || nodeType === 'Nested Loop') {
    return 'join';
  }

  if (nodeType.includes('Sort')) {
    return 'sort';
  }

  if (nodeType.includes('Aggregate') || nodeType === 'Group' || nodeType === 'WindowAgg') {
    return 'aggregate';
  }

  return nodeType === 'ModifyTable' ? 'modify' : 'other';
}
