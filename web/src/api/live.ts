import { useEffect, useRef, useState } from 'react'
import { HubConnectionBuilder, HubConnectionState, LogLevel, type HubConnection } from '@microsoft/signalr'
import { usingMocks } from './client'

// Live feed from Cargo.Api's LiveHub (/hubs/live). The API's LiveRelay turns database
// changes (V009 NOTIFY triggers) into these events, about half a second after they happen.
// Pages still poll; live events just make them refresh sooner.

export interface LiveAlert {
  alertId: number
  shipmentId: string | null
  truckId: string
  action: 'raised' | 'acknowledged'
}

export interface LiveEvents {
  /** readings were stored for these trucks */
  readings: { truckIds: string[] }
  /** alerts were raised or acknowledged */
  alerts: { alerts: LiveAlert[] }
  /** shipments were created, or their verdict, flags, trip times, or review changed */
  shipments: { shipmentIds: string[] }
  /** the connection came back after a drop: anything may have changed meanwhile */
  resync: Record<string, never>
}

export type LiveStatus = 'off' | 'connecting' | 'live' | 'reconnecting'

type Handler = (payload: unknown) => void

const handlers = new Map<keyof LiveEvents, Set<Handler>>()
const statusListeners = new Set<(s: LiveStatus) => void>()
let status: LiveStatus = 'off'
let connection: HubConnection | null = null

const RETRY_MS = 5_000

function setStatus(next: LiveStatus) {
  status = next
  statusListeners.forEach((l) => l(next))
}

function emit<K extends keyof LiveEvents>(event: K, payload: LiveEvents[K]) {
  handlers.get(event)?.forEach((h) => h(payload))
}

/** Starts the shared connection on first use. Mock mode has no hub, so it stays off. */
function ensureConnection() {
  if (usingMocks || connection) return
  const conn = new HubConnectionBuilder()
    .withUrl('/hubs/live')
    .withAutomaticReconnect()
    .configureLogging(LogLevel.Warning)
    .build()
  connection = conn

  const start = () => {
    if (conn.state !== HubConnectionState.Disconnected) return
    if (status !== 'reconnecting') setStatus('connecting')
    conn.start()
      .then(() => {
        const wasDown = status === 'reconnecting'
        setStatus('live')
        if (wasDown) emit('resync', {})
      })
      .catch(() => {
        setStatus('reconnecting')
        setTimeout(start, RETRY_MS)
      })
  }

  for (const event of ['readings', 'alerts', 'shipments'] as const) {
    conn.on(event, (payload: unknown) => handlers.get(event)?.forEach((h) => h(payload)))
  }
  conn.onreconnecting(() => setStatus('reconnecting'))
  conn.onreconnected(() => {
    setStatus('live')
    emit('resync', {})
  })
  // Automatic reconnect gave up (or the first start failed): keep trying in the background.
  conn.onclose(() => {
    setStatus('reconnecting')
    setTimeout(start, RETRY_MS)
  })

  start()
}

/**
 * Calls `handler` for each `event`. With `throttleMs`, calls it at most that often (the
 * first right away, then one more at the end of the window), for handlers that reload a
 * lot of data. The handler can change between renders without resubscribing.
 */
export function useLive<K extends keyof LiveEvents>(
  event: K,
  handler: (payload: LiveEvents[K]) => void,
  throttleMs = 0,
) {
  const latest = useRef(handler)
  useEffect(() => { latest.current = handler })

  useEffect(() => {
    ensureConnection()
    let last = 0
    let pending: LiveEvents[K] | null = null
    let timer: ReturnType<typeof setTimeout> | undefined

    const fire = (payload: LiveEvents[K]) => {
      last = Date.now()
      latest.current(payload)
    }
    const h: Handler = (raw) => {
      const payload = raw as LiveEvents[K]
      const wait = last + throttleMs - Date.now()
      if (throttleMs === 0 || wait <= 0) return fire(payload)
      pending = payload
      if (!timer) {
        timer = setTimeout(() => {
          timer = undefined
          if (pending) fire(pending)
          pending = null
        }, wait)
      }
    }

    let set = handlers.get(event)
    if (!set) handlers.set(event, (set = new Set()))
    set.add(h)
    return () => { set.delete(h); clearTimeout(timer) }
  }, [event, throttleMs])
}

/** The live connection's state, for the top bar's indicator. */
export function useLiveStatus(): LiveStatus {
  const [s, setS] = useState(status)
  useEffect(() => {
    ensureConnection()
    statusListeners.add(setS)
    setS(status)
    return () => { statusListeners.delete(setS) }
  }, [])
  return s
}
