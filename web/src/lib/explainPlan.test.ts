import { describe, expect, it } from 'vitest';
import { estimateSeverity, nodeLabel, operatorFamily, parseExplain, type ParsedPlan, type PlanTreeNode } from './explainPlan';

function node(plan: ParsedPlan, index: number): PlanTreeNode {
  const found = plan.nodes[index];
  if (!found) throw new Error(`no node #${String(index)}`);
  return found;
}

const analyzed = [
  {
    Plan: {
      'Node Type': 'Limit',
      'Startup Cost': 0.42,
      'Total Cost': 85.1,
      'Plan Rows': 20,
      'Actual Rows': 20,
      'Actual Loops': 1,
      'Actual Total Time': 0.05,
      Plans: [
        {
          'Node Type': 'Index Scan',
          'Index Name': 'ix_orders_customer_created',
          'Relation Name': 'orders',
          Alias: 'o',
          'Startup Cost': 0.42,
          'Total Cost': 85.1,
          'Plan Rows': 5,
          'Actual Rows': 2000,
          'Actual Loops': 1,
          'Actual Total Time': 0.04,
          'Index Cond': '(customer_id = 4242)',
          'Shared Hit Blocks': 12,
        },
        {
          'Node Type': 'Seq Scan',
          'Relation Name': 'customers',
          'Plan Rows': 1,
          'Actual Rows': 1,
          'Actual Loops': 3,
          'Actual Total Time': 0.002,
          Filter: '(id = 4242)',
          'Rows Removed by Filter': 49999,
        },
      ],
    },
    'Planning Time': 0.2,
    'Execution Time': 0.07,
  },
];

describe('parseExplain', () => {
  it('builds a tree with stable ids, timings and estimate errors', () => {
    const plan = parseExplain(JSON.stringify(analyzed));

    expect(plan.isAnalyzed).toBe(true);
    expect(plan.planningTimeMs).toBe(0.2);
    expect(plan.executionTimeMs).toBe(0.07);
    expect(plan.nodes.map((n) => n.id)).toEqual(['0', '0.0', '0.1']);

    const [limit, scan, seq] = plan.nodes;
    expect(scan?.estimateError).toBe(400);
    expect(scan?.condition).toBe('(customer_id = 4242)');
    expect(seq?.inclusiveTimeMs).toBeCloseTo(0.006);
    expect(seq?.rowsRemovedByFilter).toBe(49999);
    // 0.05 inclusive − 0.04 − 0.006 for the children.
    expect(limit?.exclusiveTimeMs).toBeCloseTo(0.004);
  });

  it('accepts a bare plan object without ANALYZE data', () => {
    const plan = parseExplain({ Plan: { 'Node Type': 'Seq Scan', 'Relation Name': 'orders', 'Plan Rows': 10, 'Total Cost': 5 } });

    expect(plan.isAnalyzed).toBe(false);
    expect(plan.root.actualRows).toBeNull();
    expect(plan.root.estimateError).toBeNull();
    expect(estimateSeverity(plan.root)).toBe('ok');
  });

  it('rejects documents without a plan', () => {
    expect(() => parseExplain('{"foo": 1}')).toThrow(/missing "Plan"/);
  });
});

describe('parallel plans', () => {
  it('does not multiply worker loops into wall-clock time below a Gather', () => {
    const plan = parseExplain({
      Plan: {
        'Node Type': 'Gather Merge',
        'Actual Rows': 20,
        'Actual Loops': 1,
        'Actual Total Time': 19,
        Plans: [{ 'Node Type': 'Seq Scan', 'Actual Rows': 10, 'Actual Loops': 3, 'Actual Total Time': 15.4 }],
      },
    });

    expect(plan.nodes[1]?.inclusiveTimeMs).toBeCloseTo(15.4);
    expect(plan.root.exclusiveTimeMs).toBeCloseTo(3.6);
  });

  it('still multiplies loops of a nested-loop inner side', () => {
    const plan = parseExplain({
      Plan: {
        'Node Type': 'Nested Loop',
        'Actual Rows': 100,
        'Actual Loops': 1,
        'Actual Total Time': 5,
        Plans: [{ 'Node Type': 'Index Scan', 'Actual Rows': 1, 'Actual Loops': 100, 'Actual Total Time': 0.02 }],
      },
    });

    expect(plan.nodes[1]?.inclusiveTimeMs).toBeCloseTo(2);
  });
});

describe('estimateSeverity', () => {
  it('flags 10x as warning and 100x as critical once rows are significant', () => {
    const plan = parseExplain(analyzed);
    expect(estimateSeverity(node(plan, 1))).toBe('critical');

    const warning = parseExplain({ Plan: { 'Node Type': 'Seq Scan', 'Plan Rows': 100, 'Actual Rows': 1500, 'Actual Loops': 1 } });
    expect(estimateSeverity(warning.root)).toBe('warning');

    const tiny = parseExplain({ Plan: { 'Node Type': 'Seq Scan', 'Plan Rows': 1, 'Actual Rows': 50, 'Actual Loops': 1 } });
    expect(estimateSeverity(tiny.root)).toBe('ok');
  });
});

describe('labels', () => {
  it('describes operators and groups them into families', () => {
    const plan = parseExplain(analyzed);
    expect(nodeLabel(node(plan, 1))).toBe('Index Scan using ix_orders_customer_created on orders o');
    expect(operatorFamily('Seq Scan')).toBe('scan-seq');
    expect(operatorFamily('Bitmap Heap Scan')).toBe('scan-index');
    expect(operatorFamily('Hash Join')).toBe('join');
    expect(operatorFamily('Nested Loop')).toBe('join');
    expect(operatorFamily('Incremental Sort')).toBe('sort');
    expect(operatorFamily('HashAggregate')).toBe('aggregate');
    expect(operatorFamily('ModifyTable')).toBe('modify');
    expect(operatorFamily('Limit')).toBe('other');
  });
});
