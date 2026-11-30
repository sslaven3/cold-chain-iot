import { useEffect, useMemo, useRef, useState, type FormEvent, type ReactNode } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import {
  api, ApiError, saveWriteKey, savedWriteKey, usingMocks,
  type ContainerType, type ShipmentSummary, type Truck,
} from '../api/client'
import { fmtTemp } from '../format'
import { PLACES, PROFILE_FOR, placeFor } from '../reference'

const CONTAINERS: ContainerType[] = ['can', 'bottle', 'keg']

interface Form {
  shipmentId: string
  beerName: string
  brewer: string
  batchId: string
  containerType: ContainerType
  packagingMaterial: string
  origin: string
  destination: string
  truckId: string
  departNow: boolean
}

const EMPTY: Form = {
  shipmentId: '', beerName: '', brewer: '', batchId: '', containerType: 'can',
  packagingMaterial: '', origin: '', destination: '', truckId: '', departNow: false,
}

// POST /api/shipments, then optionally /depart. The verdict starts as Pending.
export default function NewShipment() {
  const navigate = useNavigate()
  const [form, setForm] = useState<Form>(EMPTY)
  const [writeKey, setWriteKey] = useState(savedWriteKey)
  const [trucks, setTrucks] = useState<Truck[] | null>(null)
  const [shipments, setShipments] = useState<ShipmentSummary[]>([])
  const [loadError, setLoadError] = useState<string | null>(null)
  const [errors, setErrors] = useState<Record<string, string[]>>({})
  const [message, setMessage] = useState<ReactNode>(null)
  const [saving, setSaving] = useState(false)
  const messageRef = useRef<HTMLParagraphElement>(null)

  // The form is long: bring a failure into view instead of leaving it above the fold.
  useEffect(() => {
    if (message) messageRef.current?.scrollIntoView({ behavior: 'smooth', block: 'center' })
  }, [message])

  useEffect(() => {
    Promise.all([api.trucks(), api.shipments()])
      .then(([t, s]) => { setTrucks(t); setShipments(s) })
      .catch((e: Error) => setLoadError(e.message))
  }, [])

  // Carrier names come from the shipment list (the trucks endpoint has only ids).
  const carrierName = useMemo(() => {
    const names = new Map(shipments.map((s) => [s.carrierId, s.carrierName]))
    return (id: string) => names.get(id) ?? id
  }, [shipments])

  // A truck carries one shipment at a time, so show what each one is carrying now.
  const carrying = useMemo(
    () => new Map(shipments.filter((s) => s.status === 'in_transit').map((s) => [s.truckId, s.shipmentId])),
    [shipments],
  )

  const set = <K extends keyof Form>(key: K, value: Form[K]) => setForm((f) => ({ ...f, [key]: value }))
  const truck = trucks?.find((t) => t.truckId === form.truckId)
  const profile = PROFILE_FOR[form.containerType]

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!truck) return
    setErrors({})
    setMessage(null)
    setSaving(true)
    saveWriteKey(writeKey.trim())

    let created
    try {
      created = await api.createShipment({
        shipmentId: form.shipmentId.trim() || undefined,
        batchId: form.batchId.trim(),
        beerName: form.beerName.trim(),
        brewer: form.brewer.trim(),
        containerType: form.containerType,
        packagingMaterial: form.packagingMaterial.trim() || undefined,
        profileId: profile.profileId,
        carrierId: truck.carrierId,
        truckId: truck.truckId,
        origin: placeFor(form.origin),
        destination: placeFor(form.destination),
      })
    } catch (err) {
      setSaving(false)
      if (err instanceof ApiError && (err.status === 401 || err.status === 403)) {
        setErrors({ writeKey: [err.message] })
        setMessage(err.status === 401 ? 'The API write key was missing or wrong.' : err.message)
      } else if (err instanceof ApiError) {
        setErrors(err.errors)
        setMessage(Object.keys(err.errors).length ? 'Fix the fields marked below.' : err.message)
      } else {
        setMessage((err as Error).message)
      }
      return
    }

    // The shipment exists now, so a failed departure is reported on its page:
    // staying on the form would invite a second, duplicate shipment.
    let notice: string | undefined
    if (form.departNow) {
      try {
        await api.depart(created.shipmentId)
      } catch (err) {
        notice = `Created ${created.shipmentId}, but it couldn't depart: ${(err as Error).message}`
      }
    }

    navigate(`/shipments/${created.shipmentId}`, { state: { notice } })
  }

  return (
    <section className="new-shipment">
      <Link to="/shipments" className="sub">← All shipments</Link>
      <h1>New shipment</h1>
      <p className="sub">
        It starts as scheduled with the verdict Pending. Depart and arrive it from its page,
        or depart it now.
      </p>

      {usingMocks && <p className="error">Mock mode can't create shipments. Run against Cargo.Api.</p>}
      {loadError && <p className="error">Couldn't load trucks: {loadError}</p>}
      {message && <p className="error" role="alert" ref={messageRef}>{message}</p>}

      <form className="card form" onSubmit={submit}>
        <fieldset>
          <legend>Product</legend>
          <Field label="Beer" name="beerName" errors={errors}>
            <input required value={form.beerName} onChange={(e) => set('beerName', e.target.value)} />
          </Field>
          <Field label="Brewer" name="brewer" errors={errors}>
            <input required value={form.brewer} onChange={(e) => set('brewer', e.target.value)} />
          </Field>
          <Field label="Batch" name="batchId" errors={errors}>
            <input required value={form.batchId} placeholder="BW-2026-120"
              onChange={(e) => set('batchId', e.target.value)} />
          </Field>
          <Field label="Container" name="containerType" errors={errors}
            hint={`Profile: ${profile.name}, ${fmtTemp(profile.minC)} to ${fmtTemp(profile.maxC)}`}>
            <select value={form.containerType}
              onChange={(e) => set('containerType', e.target.value as ContainerType)}>
              {CONTAINERS.map((c) => <option key={c} value={c}>{c}</option>)}
            </select>
          </Field>
          <Field label="Packaging (optional)" name="packagingMaterial" errors={errors}>
            <input value={form.packagingMaterial} placeholder="amber glass"
              onChange={(e) => set('packagingMaterial', e.target.value)} />
          </Field>
        </fieldset>

        <fieldset>
          <legend>Route</legend>
          <Field label="From" name="origin.name" errors={errors} hint={placeHint(form.origin)}>
            <input required list="wv-places" value={form.origin}
              onChange={(e) => set('origin', e.target.value)} />
          </Field>
          <Field label="To" name="destination.name" errors={errors} hint={placeHint(form.destination)}>
            <input required list="wv-places" value={form.destination}
              onChange={(e) => set('destination', e.target.value)} />
          </Field>
          <datalist id="wv-places">
            {PLACES.map((p) => <option key={p.name} value={p.name} />)}
          </datalist>
        </fieldset>

        <fieldset>
          <legend>Truck</legend>
          <Field label="Truck" name="truckId" errors={errors}
            hint={truck ? `Carrier: ${carrierName(truck.carrierId)}${truck.refrigerated ? ' · refrigerated' : ''}` : undefined}>
            <select required value={form.truckId} onChange={(e) => set('truckId', e.target.value)}
              disabled={!trucks}>
              <option value="">{trucks ? 'Choose a truck' : 'Loading…'}</option>
              {trucks?.map((t) => (
                <option key={t.truckId} value={t.truckId}>
                  {t.truckId} · {carrierName(t.carrierId)}
                  {carrying.has(t.truckId) ? ` · carrying ${carrying.get(t.truckId)}` : ''}
                </option>
              ))}
            </select>
          </Field>
          <label className="check">
            <input type="checkbox" checked={form.departNow}
              onChange={(e) => set('departNow', e.target.checked)} />
            Depart now
          </label>
          {form.departNow && carrying.has(form.truckId) && (
            <p className="sub warn-text">
              {form.truckId} is carrying {carrying.get(form.truckId)}, so it can't depart until that
              one arrives.
            </p>
          )}
        </fieldset>

        <fieldset>
          <legend>Optional</legend>
          <Field label="Shipment ID" name="shipmentId" errors={errors}
            hint="Leave empty to get one like SHIP-1A2B3C4D.">
            <input value={form.shipmentId} onChange={(e) => set('shipmentId', e.target.value)} />
          </Field>
        </fieldset>

        <fieldset>
          <legend>Write key</legend>
          <Field label="API write key" name="writeKey" errors={errors}
            hint="API_WRITE_KEY from the server's .env. Remembered in this browser only.">
            <input type="password" required autoComplete="off" value={writeKey}
              onChange={(e) => setWriteKey(e.target.value)} />
          </Field>
        </fieldset>

        <div className="form-actions">
          <button type="submit" className="primary" disabled={saving || !trucks || usingMocks}>
            {saving ? 'Creating…' : form.departNow ? 'Create and depart' : 'Create shipment'}
          </button>
          <Link to="/shipments">Cancel</Link>
        </div>
      </form>
    </section>
  )
}

function placeHint(name: string) {
  if (!name.trim()) return undefined
  const p = placeFor(name)
  return p.lat == null ? 'Not a listed town: saved without coordinates.' : `ZIP ${p.zip}`
}

function Field({ label, name, errors, hint, children }: {
  label: string
  name: string
  errors: Record<string, string[]>
  hint?: string
  children: ReactNode
}) {
  const messages = errors[name]
  return (
    <label className={messages ? 'field invalid' : 'field'}>
      <span className="field-label">{label}</span>
      {children}
      {messages?.map((m) => <span key={m} className="field-error">{m}</span>)}
      {!messages && hint && <span className="sub">{hint}</span>}
    </label>
  )
}
