import type { PlanTreeNode } from './explainPlan';

export interface LayoutPosition {
  x: number;
  y: number;
}

export interface LayoutOptions {
  nodeWidth: number;
  horizontalGap: number;
  levelHeight: number;
}

export const DEFAULT_LAYOUT: LayoutOptions = { nodeWidth: 280, horizontalGap: 36, levelHeight: 190 };

/**
 * Tidy top-down tree layout: leaves are placed left to right, every parent is centred above its children.
 * Deterministic and O(n), which is all a plan tree needs.
 */
export function layoutPlan(root: PlanTreeNode, options: LayoutOptions = DEFAULT_LAYOUT): Map<string, LayoutPosition> {
  const positions = new Map<string, LayoutPosition>();
  const step = options.nodeWidth + options.horizontalGap;
  let nextLeft = 0;

  const place = (node: PlanTreeNode): number => {
    let x: number;
    if (node.children.length === 0) {
      x = nextLeft;
      nextLeft += step;
    } else {
      const childXs = node.children.map(place);
      const first = childXs[0] ?? 0;
      const last = childXs[childXs.length - 1] ?? first;
      x = (first + last) / 2;
    }

    positions.set(node.id, { x, y: node.depth * options.levelHeight });
    return x;
  };

  place(root);
  return positions;
}
