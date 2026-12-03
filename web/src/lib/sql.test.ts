import { describe, expect, it } from 'vitest';
import { slugify, statementKind } from './sql';

describe('statementKind', () => {
  it.each([
    ['select 1', 'SELECT'],
    ['  -- comment\nINSERT INTO t VALUES (1)', 'INSERT'],
    ['/* hint */ update t set a = 1', 'UPDATE'],
    ['DELETE FROM t', 'DELETE'],
    ['WITH x AS (SELECT 1) DELETE FROM t USING x', 'DELETE'],
    ['WITH a AS (SELECT 1), b AS (SELECT 2) SELECT * FROM a, b', 'SELECT'],
    ['VACUUM t', 'OTHER'],
  ] as const)('%s → %s', (sql, kind) => {
    expect(statementKind(sql)).toBe(kind);
  });
});

describe('slugify', () => {
  it('makes readable ids and falls back for empty text', () => {
    expect(slugify('Orders by Customer!', 'q')).toBe('orders-by-customer');
    expect(slugify('***', 'query-1')).toBe('query-1');
  });
});
