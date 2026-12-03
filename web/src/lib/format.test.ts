import { describe, expect, it } from 'vitest';
import { formatBytes, formatCompact, formatMs, formatPercent, formatSpeedup } from './format';

describe('format', () => {
  it('formats latencies across magnitudes', () => {
    expect(formatMs(null)).toBe('—');
    expect(formatMs(0.018)).toBe('0.018 ms');
    expect(formatMs(2.5)).toBe('2.50 ms');
    expect(formatMs(15.18)).toBe('15.2 ms');
    expect(formatMs(1500)).toBe('1.50 s');
  });

  it('formats sizes, counts, percentages and speedups', () => {
    expect(formatBytes(512)).toBe('512 B');
    expect(formatBytes(8192)).toBe('8 kB');
    expect(formatBytes(22 * 1024 * 1024)).toBe('22.0 MB');
    expect(formatCompact(1_250_000)).toBe('1.3M');
    expect(formatCompact(42_000)).toBe('42.0k');
    expect(formatCompact(3.14159)).toBe('3.14');
    expect(formatPercent(99.99)).toBe('99.99%');
    expect(formatPercent(42.04)).toBe('42.0%');
    expect(formatSpeedup(843.3)).toBe('843×');
    expect(formatSpeedup(2.25)).toBe('2.3×');
    expect(formatSpeedup(null)).toBe('∞');
  });
});
