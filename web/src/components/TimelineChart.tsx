import {
  CartesianGrid, ComposedChart, Line, ReferenceArea, ReferenceLine, ResponsiveContainer,
  Tooltip, XAxis, YAxis,
} from 'recharts'
import type { BandState, CoverageGap, Excursion, ProductProfile, Timeline } from '../api/client'
import { between, cToF, fmtF, fmtTemp, fmtTime, tzLabel } from '../format'

const BAND_LABEL: Record<BandState, string> = {
  safe: 'Safe',
  excursion: 'Excursion',
  no_data: 'No Data',
  backfilled: 'Backfilled',
}

// The band strip sits directly above the chart's plot area, so both use these insets.
const Y_AXIS_WIDTH = 48
const RIGHT_INSET = 16

const ms = (iso: string) => new Date(iso).getTime()

interface Props {
  timeline: Timeline
  profile: ProductProfile
  excursions: Excursion[]
  gaps: CoverageGap[]
  inTransit: boolean
}

export default function TimelineChart({ timeline, profile, excursions, gaps, inTransit }: Props) {
  if (!timeline.from || !timeline.to) {
    return <p className="muted">Not departed yet, so there are no readings.</p>
  }
  const from = ms(timeline.from), to = ms(timeline.to), span = to - from

  // A break of more than 2 min in the 1-minute series becomes a null point, so the line
  // stops at missing data instead of drawing straight across it.
  const data: { t: number; cargoMax: number | null; cargoMin: number | null; ambient: number | null; buffered: boolean }[] = []
  for (const p of timeline.series) {
    const t = ms(p.t)
    const prev = data[data.length - 1]
    if (prev && t - prev.t > 120_000) {
      data.push({ t: prev.t + 60_000, cargoMax: null, cargoMin: null, ambient: null, buffered: false })
    }
    // plotted in °F, like every temperature on the dashboard
    data.push({ t, cargoMax: cToF(p.cargoMaxC), cargoMin: cToF(p.cargoMinC),
      ambient: p.ambientC == null ? null : cToF(p.ambientC), buffered: p.buffered })
  }

  // a tick every 30 or 60 minutes, on the hour/half hour
  const step = span > 6 * 3_600_000 ? 3_600_000 : 1_800_000
  const ticks: number[] = []
  for (let t = Math.ceil(from / step) * step; t <= to; t += step) ticks.push(t)

  const temps = data.flatMap((d) => [d.cargoMax, d.cargoMin, d.ambient]).filter((v): v is number => v != null)
  const minF = cToF(profile.minTempC), maxF = cToF(profile.maxTempC)
  const yMin = Math.floor(Math.min(minF, ...temps) / 5) * 5 - 5
  const yMax = Math.ceil(Math.max(maxF, ...temps) / 5) * 5 + 5

  const yStep = yMax - yMin > 60 ? 20 : yMax - yMin > 30 ? 10 : 5
  const yTicks: number[] = []
  for (let v = Math.ceil(yMin / yStep) * yStep; v <= yMax; v += yStep) yTicks.push(v)

  // Merge neighbouring bands with the same state, so the strip draws one segment per run.
  const runs: { start: string; end: string; state: BandState; readings: number; cargoMaxC: number | null }[] = []
  for (const b of timeline.bands) {
    const last = runs[runs.length - 1]
    if (last && last.state === b.state && last.end === b.start) {
      last.end = b.end
      last.readings += b.readings
      if (b.cargoMaxC != null) last.cargoMaxC = Math.max(last.cargoMaxC ?? b.cargoMaxC, b.cargoMaxC)
    } else {
      runs.push({ start: b.start, end: b.end, state: b.state, readings: b.readings, cargoMaxC: b.cargoMaxC })
    }
  }

  const tempExcursions = excursions.filter((e) => e.excursionType === 'heat' || e.excursionType === 'freeze')

  return (
    <div className="timeline">
      <div className="band-strip" style={{ marginLeft: Y_AXIS_WIDTH, marginRight: RIGHT_INSET }}
        role="img" aria-label="Data state over time">
        {runs.map((b) => {
          const left = ((ms(b.start) - from) / span) * 100
          const width = ((Math.min(ms(b.end), to) - Math.max(ms(b.start), from)) / span) * 100
          return (
            <span key={b.start} className={`band band-${b.state}`}
              style={{ left: `${Math.max(left, 0)}%`, width: `${width}%` }}
              title={`${fmtTime(b.start)}–${fmtTime(b.end)}: ${BAND_LABEL[b.state]}` +
                (b.readings ? `, ${b.readings} readings, max ${fmtTemp(b.cargoMaxC)}` : '')} />
          )
        })}
      </div>

      <div className="chart">
        <ResponsiveContainer width="100%" height={300}>
          <ComposedChart data={data} margin={{ top: 8, right: RIGHT_INSET, left: 0, bottom: 0 }}>
            <CartesianGrid stroke="var(--border)" vertical={false} />
            <XAxis dataKey="t" type="number" scale="time" domain={[from, to]} ticks={ticks}
              tickFormatter={fmtTime} stroke="var(--muted)" fontSize={12} />
            <YAxis width={Y_AXIS_WIDTH} domain={[yMin, yMax]} ticks={yTicks} stroke="var(--muted)" fontSize={12}
              tickFormatter={(v: number) => `${v}°F`} />

            {gaps.map((g) => (
              <ReferenceArea key={`gap-${g.id}`} x1={ms(g.gapStartTime)} x2={g.gapEndTime ? ms(g.gapEndTime) : to}
                fill={g.state === 'lost' ? 'var(--nodata)' : g.state === 'open' ? 'var(--warn)' : 'var(--backfilled)'}
                fillOpacity={0.25}
                ifOverflow="hidden" />
            ))}
            {tempExcursions.map((e) => (
              <ReferenceArea key={`exc-${e.id}`} x1={ms(e.startedAt)} x2={e.endedAt ? ms(e.endedAt) : to}
                fill="var(--excursion)" fillOpacity={0.15} ifOverflow="hidden" />
            ))}

            <ReferenceLine y={maxF} stroke="var(--excursion)" strokeDasharray="4 3"
              label={{ value: `max ${fmtTemp(profile.maxTempC)}`, position: 'insideTopRight', fill: 'var(--excursion)', fontSize: 11 }} />
            <ReferenceLine y={minF} stroke="var(--freeze)" strokeDasharray="4 3"
              label={{ value: `min ${fmtTemp(profile.minTempC)}`, position: 'insideBottomRight', fill: 'var(--freeze)', fontSize: 11 }} />

            <Line dataKey="ambient" name="Ambient" stroke="var(--muted)" strokeDasharray="5 4"
              dot={false} strokeWidth={1.5} isAnimationActive={false} />
            <Line dataKey="cargoMin" name="Cargo (coolest probe)" stroke="var(--accent)" strokeOpacity={0.45}
              dot={false} strokeWidth={1.5} isAnimationActive={false} />
            <Line dataKey="cargoMax" name="Cargo (warmest probe)" stroke="var(--accent)"
              dot={false} strokeWidth={2.5} isAnimationActive={false} />

            <Tooltip
              labelFormatter={(t: number) => `${fmtTime(t)} ${tzLabel(t)}`}
              formatter={(v: number, name: string) => [fmtF(v), name]}
              contentStyle={{ background: 'var(--surface)', border: '1px solid var(--border)', borderRadius: 6 }}
            />
          </ComposedChart>
        </ResponsiveContainer>
      </div>

      <ul className="legend">
        {(Object.keys(BAND_LABEL) as BandState[]).map((s) => (
          <li key={s}><span className={`swatch band-${s}`} />{BAND_LABEL[s]}</li>
        ))}
        <li><span className="line-swatch cargo" />Cargo, warmest probe</li>
        <li><span className="line-swatch ambient" />Ambient</li>
      </ul>
      <p className="sub">
        Times in {tzLabel(from)}. {between(timeline.from, timeline.to)} from departure to{' '}
        {inTransit ? 'now' : 'arrival'}. Each band covers {timeline.bucketMinutes} minutes.
      </p>
    </div>
  )
}
