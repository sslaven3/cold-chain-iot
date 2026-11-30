import { useState } from 'react'
import { Link } from 'react-router-dom'
import {
  api, ApiError, saveName, savedName, saveWriteKey, savedWriteKey, usingMocks, type Alert,
} from '../api/client'
import { fmtDateTime } from '../format'

/** Fired after an acknowledge, so the nav badge refreshes without waiting for its poll. */
export const ALERTS_CHANGED = 'coldchain:alerts-changed'

const typeLabel: Record<Alert['alertType'], string> = {
  excursion: 'Excursion',
  verdict_changed: 'Verdict',
  coverage_gap: 'Coverage gap',
  offline: 'Offline',
}

/**
 * Alerts, newest first, with an Acknowledge button on open ones. Acknowledging needs a
 * name (recorded in audit_log) and the API write key; both are asked for once and
 * remembered in this browser.
 */
export default function AlertList({ alerts, showShipment = true, onAcknowledged }: {
  alerts: Alert[]
  showShipment?: boolean
  onAcknowledged: (alert: Alert) => void
}) {
  const [name, setName] = useState(savedName)
  const [writeKey, setWriteKey] = useState(savedWriteKey)
  const [askCredentials, setAskCredentials] = useState(false)
  const [busyId, setBusyId] = useState<number | null>(null)
  const [error, setError] = useState<string | null>(null)
  const ready = name.trim() !== '' && writeKey.trim() !== ''

  async function acknowledge(alert: Alert) {
    if (!ready) {
      setAskCredentials(true)
      return
    }
    setBusyId(alert.id)
    setError(null)
    saveName(name.trim())
    saveWriteKey(writeKey.trim())
    try {
      onAcknowledged(await api.acknowledgeAlert(alert.id, name.trim()))
      setAskCredentials(false)
      window.dispatchEvent(new Event(ALERTS_CHANGED))
    } catch (err) {
      setError((err as Error).message)
      if (err instanceof ApiError && err.status === 401) setAskCredentials(true)
    } finally {
      setBusyId(null)
    }
  }

  if (alerts.length === 0) return <p className="muted">No alerts.</p>

  return (
    <>
      {(askCredentials || error) && (
        <div className="actions">
          <input aria-label="Your name" placeholder="Your name (for the audit log)" value={name}
            onChange={(e) => setName(e.target.value)} />
          <input type="password" autoComplete="off" aria-label="API write key" placeholder="API write key"
            value={writeKey} onChange={(e) => setWriteKey(e.target.value)} />
          {!ready && <span className="sub">Both are needed to acknowledge, then click Acknowledge again.</span>}
          {error && <p className="error" role="alert">{error}</p>}
        </div>
      )}
      <ul className="alert-list">
        {alerts.map((a) => (
          <li key={a.id} className={a.acknowledgedAt ? 'alert acked' : 'alert'}>
            <div className="alert-tags">
              <span className={`chip sev-${a.severity}`}>{a.severity}</span>
              <span className="chip">{typeLabel[a.alertType]}</span>
              {a.retroactive && (
                <span className="chip retro" title="Found only after the truck replayed readings it buffered while offline">
                  retroactive
                </span>
              )}
            </div>
            <div className="alert-body">
              <div>{a.message}</div>
              <div className="sub">
                {fmtDateTime(a.raisedAt)} · {a.truckId}
                {showShipment && a.shipmentId && (
                  <> · <Link to={`/shipments/${a.shipmentId}`}>{a.shipmentId}</Link></>
                )}
              </div>
            </div>
            <div className="alert-ack">
              {a.acknowledgedAt ? (
                <span className="sub">
                  Acknowledged by {a.acknowledgedBy ?? 'someone'}<br />{fmtDateTime(a.acknowledgedAt)}
                </span>
              ) : !usingMocks && (
                <button type="button" className="secondary" disabled={busyId === a.id}
                  onClick={() => acknowledge(a)}>
                  {busyId === a.id ? 'Saving…' : 'Acknowledge'}
                </button>
              )}
            </div>
          </li>
        ))}
      </ul>
    </>
  )
}
