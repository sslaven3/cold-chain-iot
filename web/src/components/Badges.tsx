import type { FlagType, ReviewOutcome, Verdict } from '../api/client'

// "Never a false safe": only Not Flagged is green. Incomplete gets its own amber style
// and wording, so missing data never reads as a pass.
const verdictClass: Record<Verdict, string> = {
  'Pending': 'badge neutral',
  'Not Flagged': 'badge ok',
  'Flagged': 'badge bad',
  'Incomplete / Unable to Verify': 'badge warn',
  'Flagged + Incomplete': 'badge bad',
}

export function VerdictBadge({ verdict }: { verdict: Verdict }) {
  return <span className={verdictClass[verdict]}>{verdict}</span>
}

const reviewClass: Record<ReviewOutcome, string> = {
  'Concern Found': 'badge bad',
  'No Concern Found': 'badge ok',
  'Not Enough Information': 'badge warn',
}

export function ReviewBadge({ outcome }: { outcome: ReviewOutcome }) {
  return <span className={reviewClass[outcome]}>{outcome}</span>
}

export function FlagChips({ flags }: { flags: FlagType[] }) {
  if (flags.length === 0) return <span className="muted">—</span>
  return (
    <span className="chips">
      {flags.map((f) => <span key={f} className={`chip flag-${f}`}>{f}</span>)}
    </span>
  )
}
