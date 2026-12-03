import { describe, expect, it } from 'vitest';
import { parseExplain } from './explainPlan';
import { layoutPlan } from './planLayout';

const leaf = (type: string) => ({ 'Node Type': type });

describe('layoutPlan', () => {
  it('places leaves left to right and centres parents above their children', () => {
    const plan = parseExplain({
      Plan: {
        'Node Type': 'Hash Join',
        Plans: [leaf('Seq Scan'), { 'Node Type': 'Hash', Plans: [leaf('Index Scan')] }],
      },
    });
    const positions = layoutPlan(plan.root, { nodeWidth: 100, horizontalGap: 20, levelHeight: 50 });

    expect(positions.get('0.0')).toEqual({ x: 0, y: 50 });
    expect(positions.get('0.1.0')).toEqual({ x: 120, y: 100 });
    expect(positions.get('0.1')).toEqual({ x: 120, y: 50 });
    expect(positions.get('0')).toEqual({ x: 60, y: 0 });
  });

  it('never overlaps nodes on the same level', () => {
    const plan = parseExplain({
      Plan: { 'Node Type': 'Append', Plans: [leaf('A'), leaf('B'), { 'Node Type': 'C', Plans: [leaf('D'), leaf('E')] }] },
    });
    const positions = [...layoutPlan(plan.root).values()];
    const levels = new Set(positions.map((p) => p.y));
    for (const y of levels) {
      const xs = positions.filter((p) => p.y === y).map((p) => p.x).sort((a, b) => a - b);
      xs.slice(1).forEach((x, i) => {
        expect(x - (xs[i] ?? Number.NEGATIVE_INFINITY)).toBeGreaterThanOrEqual(280);
      });
    }
  });
});
