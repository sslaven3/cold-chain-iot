import { useState, type FormEvent } from 'react'
import {
  api, ApiError, saveName, savedName, saveWriteKey, savedWriteKey, usingMocks,
  type ReviewOutcome, type ShipmentDetail,
} from '../api/client'
import { fmtDateTime } from '../format'
import { ReviewBadge } from './Badges'

const OUTCOMES: { value: ReviewOutcome; hint: string }[] = [
  { value: 'Concern Found', hint: 'The cargo may be damaged: hold it or follow up.' },
  { value: 'No Concern Found', hint: 'Checked: the cargo is fine.' },
  { value: 'Not Enough Information', hint: "The data can't settle it either way." },
]

/**
 * A quality reviewer's outcome on an arrived shipment (the SENG564 audit workflow).
 * Reviews are append-only: a new one adds to the history, and the latest outcome is
 * the shipment's. Needs a reviewer name and the API write key, remembered in the browser.
 */
export default function ReviewCard({ shipment, onReviewed }: {
  shipment: ShipmentDetail
  onReviewed: () => void
}) {
  const [outcome, setOutcome] = useState<ReviewOutcome | ''>('')
  const [notes, setNotes] = useState('')
  const [reviewer, setReviewer] = useState(savedName)
  const [writeKey, setWriteKey] = useState(savedWriteKey)
  const [askKey, setAskKey] = useState(() => !savedWriteKey())
  const [errors, setErrors] = useState<Record<string, string[]>>({})
  const [message, setMessage] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const arrived = shipment.status === 'arrived'
  const reviews = [...shipment.reviews].reverse() // newest first

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!outcome) return
    setSaving(true)
    setErrors({})
    setMessage(null)
    saveName(reviewer.trim())
    saveWriteKey(writeKey.trim())
    try {
      await api.reviewShipment(shipment.shipmentId, {
        outcome, reviewer: reviewer.trim(), notes: notes.trim() || undefined,
      })
      setOutcome('')
      setNotes('')
      onReviewed()
    } catch (err) {
      if (err instanceof ApiError && err.status === 401) {
        setAskKey(true)
        setMessage('The API write key was missing or wrong.')
      } else if (err instanceof ApiError && Object.keys(err.errors).length) {
        setErrors(err.errors)
      } else {
        setMessage((err as Error).message)
      }
    } finally {
      setSaving(false)
    }
  }

  return (
    <div className="card">
      <h2>Review</h2>

      {reviews.length > 0 && (
        <ul className="plain review-history">
          {reviews.map((r, i) => (
            <li key={r.id} className={i > 0 ? 'superseded' : undefined}>
              <ReviewBadge outcome={r.outcome} />{' '}
              <span className="sub">
                {r.reviewer} · {fmtDateTime(r.createdAt)}{i > 0 && ' · earlier review'}
              </span>
              {r.notes && <p className="review-notes">{r.notes}</p>}
            </li>
          ))}
        </ul>
      )}

      {!arrived ? (
        <p className="muted">Reviews open once the shipment arrives.</p>
      ) : usingMocks ? (
        reviews.length === 0 && <p className="muted">Not reviewed yet.</p>
      ) : (
        <form className="form review-form" onSubmit={submit}>
          <fieldset>
            <legend>{reviews.length ? 'Review again' : 'Record a review'}</legend>
            <div className="outcomes" role="radiogroup" aria-label="Outcome">
              {OUTCOMES.map((o) => (
                <label key={o.value} className={outcome === o.value ? 'outcome selected' : 'outcome'}>
                  <input type="radio" name="outcome" value={o.value} checked={outcome === o.value}
                    onChange={() => setOutcome(o.value)} />
                  <span>
                    <strong>{o.value}</strong>
                    <span className="sub">{o.hint}</span>
                  </span>
                </label>
              ))}
            </div>
            {errors.outcome && <span className="field-error">{errors.outcome[0]}</span>}

            <label className={errors.notes ? 'field invalid' : 'field'}>
              <span className="field-label">Notes (optional)</span>
              <textarea rows={3} maxLength={2000} value={notes} onChange={(e) => setNotes(e.target.value)}
                placeholder="What you checked and what you decided" />
              {errors.notes && <span className="field-error">{errors.notes[0]}</span>}
            </label>

            <div className="review-who">
              <label className={errors.reviewer ? 'field invalid' : 'field'}>
                <span className="field-label">Reviewer</span>
                <input required value={reviewer} onChange={(e) => setReviewer(e.target.value)}
                  placeholder="qc.yourname" />
                {errors.reviewer && <span className="field-error">{errors.reviewer[0]}</span>}
              </label>
              {askKey && (
                <label className="field">
                  <span className="field-label">API write key</span>
                  <input type="password" required autoComplete="off" value={writeKey}
                    onChange={(e) => setWriteKey(e.target.value)} />
                </label>
              )}
            </div>
          </fieldset>

          {message && <p className="error" role="alert">{message}</p>}
          <div className="form-actions">
            <button type="submit" className="primary" disabled={saving || !outcome}>
              {saving ? 'Saving…' : 'Record review'}
            </button>
            <span className="sub">Reviews can't be edited; a later one is added to the history.</span>
          </div>
        </form>
      )}
    </div>
  )
}
