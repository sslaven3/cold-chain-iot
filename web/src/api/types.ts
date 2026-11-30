// Response shapes for Cargo.Api: DRAFT, agreed in contracts/api-draft.md.
// JSON is camelCase (ASP.NET Core default); timestamps are ISO 8601 strings in UTC.
// Once Swashbuckle publishes the real spec, compare it with these and switch to
// generated types.

export type Verdict =
  | 'Pending'
  | 'Not Flagged'
  | 'Flagged'
  | 'Incomplete / Unable to Verify'
  | 'Flagged + Incomplete'

export type FlagType = 'heat' | 'freeze' | 'light' | 'shock'
export type ContainerType = 'can' | 'bottle' | 'keg'
export type ReviewOutcome = 'Concern Found' | 'No Concern Found' | 'Not Enough Information'
/** Derived from departedAt/arrivedAt. */
export type ShipmentStatus = 'scheduled' | 'in_transit' | 'arrived'

export interface Truck {
  truckId: string
  carrierId: string
  label: string | null
  refrigerated: boolean
  createdAt: string
}

export interface Place {
  name: string
  zip: string | null
  lat: number | null
  lon: number | null
}

/** GET /api/shipments */
export interface ShipmentSummary {
  shipmentId: string
  batchId: string
  beerName: string
  brewer: string
  containerType: ContainerType
  carrierId: string
  carrierName: string
  truckId: string
  refrigerated: boolean
  origin: Place
  destination: Place
  departedAt: string | null
  arrivedAt: string | null
  status: ShipmentStatus
  verdict: Verdict
  flagTypes: FlagType[]
  verdictUpdatedAt: string | null
  reviewOutcome: ReviewOutcome | null
  /** Excursions stored for this shipment (all types, open or closed). */
  excursionCount: number
}

/** POST /api/shipments body. shipmentId is generated (SHIP-XXXXXXXX) when omitted. */
export interface NewShipment {
  shipmentId?: string
  batchId: string
  beerName: string
  brewer: string
  containerType: ContainerType
  packagingMaterial?: string
  profileId: string
  carrierId: string
  truckId: string
  origin: Place
  destination: Place
}

export interface ProductProfile {
  profileId: string
  name: string
  minTempC: number
  maxTempC: number
  allowedMinutesOut: number
  maxLightLux: number | null
  maxShockG: number | null
}

export interface Excursion {
  id: number
  excursionType: FlagType
  startedAt: string
  /** null while ongoing */
  endedAt: string | null
  peakValue: number
  degreeMinutes: number | null
  detectedAt: string
  /** retroactive = found only after buffered readings arrived */
  detection: 'live' | 'retroactive'
  dataCompletenessPct: number
}

export interface CoverageGap {
  id: number
  bootId: string
  seqFrom: number
  seqTo: number
  gapStartTime: string
  gapEndTime: string | null
  state: 'open' | 'backfilled' | 'lost'
  detectedAt: string
  resolvedAt: string | null
}

export interface Review {
  id: number
  outcome: ReviewOutcome
  reviewer: string
  notes: string | null
  createdAt: string
}

/** GET /api/shipments/{id} */
export interface ShipmentDetail extends ShipmentSummary {
  profile: ProductProfile
  excursions: Excursion[]
  coverageGaps: CoverageGap[]
  reviews: Review[]
}

export type BandState = 'safe' | 'excursion' | 'no_data' | 'backfilled'

export interface TimelineBand {
  start: string
  end: string
  /** first match wins: no_data > excursion > backfilled > safe */
  state: BandState
  readings: number
  cargoMinC: number | null
  cargoMaxC: number | null
}

export interface TimelinePoint {
  t: string
  cargoMinC: number
  cargoMaxC: number
  ambientC: number | null
  doorOpen: boolean
  /** every reading in this minute arrived from the truck's buffer */
  buffered: boolean
}

/** GET /api/shipments/{id}/timeline: 5-minute bands plus a 1-minute series. */
export interface Timeline {
  shipmentId: string
  /** departedAt; null if not departed */
  from: string | null
  /** arrivedAt, or now while in transit */
  to: string | null
  bucketMinutes: number
  bands: TimelineBand[]
  series: TimelinePoint[]
}

/** GET /api/readings?shipmentId=&truckId=&from=&to=&limit= */
export interface Reading {
  shipmentId: string | null
  /** how the reading was matched to the shipment (V003 shipment_readings view) */
  linkedBy: 'device' | 'window' | null
  truckId: string
  bootId: string
  seq: number
  eventTime: string
  sentTime: string
  /** receivedAt - eventTime is delivery lateness */
  receivedAt: string
  buffered: boolean
  /** one value per probe; null when a probe has failed */
  cargoTempC: (number | null)[]
  ambientTempC: number | null
  humidityPct: number | null
  lightLux: number | null
  shockG: number | null
  doorOpen: boolean
  lat: number | null
  lon: number | null
  speedKph: number | null
  heading: number | null
  batteryPct: number | null
  rssiDbm: number | null
  bufferDepth: number | null
}

/** GET /api/alerts?shipmentId=&unacknowledged=true */
export interface Alert {
  id: number
  shipmentId: string | null
  truckId: string
  excursionId: number | null
  alertType: 'excursion' | 'coverage_gap' | 'offline' | 'verdict_changed'
  severity: 'info' | 'warning' | 'critical'
  retroactive: boolean
  message: string
  raisedAt: string
  acknowledgedAt: string | null
  acknowledgedBy: string | null
}
