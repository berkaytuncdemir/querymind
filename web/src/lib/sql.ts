export type StatementKind = 'SELECT' | 'INSERT' | 'UPDATE' | 'DELETE' | 'OTHER';

/** Classifies a statement by its first keyword, skipping comments and a leading WITH clause's CTE bodies. */
export function statementKind(sql: string): StatementKind {
  const stripped = sql
    .replace(/--[^\n]*/g, ' ')
    .replace(/\/\*[\s\S]*?\*\//g, ' ')
    .trim();
  const upper = stripped.toUpperCase();
  if (upper.startsWith('WITH')) {
    const mainKeyword = /\)\s*(SELECT|INSERT|UPDATE|DELETE)\b(?![\s\S]*\)\s*(SELECT|INSERT|UPDATE|DELETE)\b)/.exec(upper);
    return (mainKeyword?.[1] as StatementKind | undefined) ?? 'OTHER';
  }

  const first = /^(SELECT|INSERT|UPDATE|DELETE)\b/.exec(upper);
  return (first?.[1] as StatementKind | undefined) ?? 'OTHER';
}

/** Makes a stable, readable query id from free text. */
export function slugify(text: string, fallback: string): string {
  const slug = text
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, 40);
  return slug.length > 0 ? slug : fallback;
}
