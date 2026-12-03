import type { CandidateDecision } from '../api/types';

/** UI labels for the advisor's per-candidate decision (Seçildi / Elendi + reason). */
export const DECISION_LABEL: Record<CandidateDecision, { label: string; reason: string; tone: 'emerald' | 'rose' | 'amber' | 'neutral' | 'sky' }> = {
  Selected: { label: 'Seçildi', reason: 'Part of the optimal configuration', tone: 'emerald' },
  RejectedBudget: { label: 'Elendi · Bütçe', reason: 'Does not fit the remaining storage budget', tone: 'amber' },
  RejectedWritePenalty: { label: 'Elendi · Yazma Cezası', reason: 'Write maintenance cost outweighs the read gain', tone: 'rose' },
  RejectedNoReadGain: { label: 'Elendi · Kazanç Yok', reason: 'The planner gains nothing from this index', tone: 'neutral' },
  RejectedRedundant: { label: 'Elendi · Gereksiz', reason: 'Covered by a better index already in the configuration', tone: 'sky' },
};
