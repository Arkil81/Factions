import { useEffect, useMemo, useRef, useState } from 'react'
import type { MouseEvent as ReactMouseEvent } from 'react'
import type { ShockActiveDto, ShockHistoryDto, ShockIndicatorDto, ShockSampleDto, ShocksSnapshotDto } from '../types/world'
import { fetchShocks } from '../api/client'
import { fmt2, formatSpan, nearestIndex, nextTransition, projectionParts, seriesPath, windowDomain } from '../shocksFormat'

// The engine samples once a beat (30 min by default); polling at a minute shows a new beat promptly
// without re-reading the file for nothing.
const POLL_MS = 60_000

// Plot geometry in viewBox units; the SVG scales to its container's width.
const CHART_W = 960
const CHART_H = 200
const PAD_L = 30
const PAD_R = 12
const PAD_T = 8
const PAD_B = 20
const PLOT_W = CHART_W - PAD_L - PAD_R
const PLOT_H = CHART_H - PAD_T - PAD_B

function formatWhen(utc: string | null | undefined) {
  if (!utc) return '-'
  return new Date(utc).toLocaleString(undefined, {
    month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit',
  })
}

function DryMark({ dry }: { dry: boolean }) {
  return dry
    ? <span className="shock-mark shock-mark-dry" title="Recorded only: set no modifier, made no grant, performed no act">DRY</span>
    : <span className="shock-mark shock-mark-live" title="Acting on the simulation">LIVE</span>
}

function ModeBanner({ shocks }: { shocks: ShocksSnapshotDto }) {
  const cls = (armed: boolean) => armed ? 'shock-class shock-class-armed' : 'shock-class'
  return (
    <div className={`shock-banner${shocks.dry ? ' shock-banner-dry' : ' shock-banner-armed'}`}>
      <div className="shock-banner-mode">{shocks.dry ? 'DRY RUN' : 'ARMED'}</div>
      <div className="shock-banner-text">
        {shocks.dry
          ? 'The engine records what it would do and changes nothing. Only factions shocks arm ends this.'
          : 'Modifier shocks act on the simulation.'}
      </div>
      <div className="shock-classes">
        <span className={cls(!shocks.dry)}>modifiers {shocks.dry ? 'dry' : 'armed'}</span>
        <span className={cls(shocks.grantsArmed)}>grants {shocks.grantsArmed ? 'armed' : 'dry'}</span>
        <span className={cls(shocks.actsArmed)}>acts {shocks.actsArmed ? 'armed' : 'dry'}</span>
      </div>
    </div>
  )
}

/** Stagnation S and turbulence T over the window: one 0..1 axis, a hairline for each threshold, and a
 *  crosshair with both values on hover. */
function IndexChart({ shocks }: { shocks: ShocksSnapshotDto }) {
  const svgRef = useRef<SVGSVGElement>(null)
  const [hover, setHover] = useState<number>(-1)
  const { samples, tuning } = shocks

  const times = useMemo(() => samples.map(s => new Date(s.utc).getTime()), [samples])
  const [t0, t1] = windowDomain(times, new Date(shocks.at).getTime(), tuning.windowHours)
  const maxGap = Math.max(1, tuning.beatMinutes) * 60_000 * 2.5
  const sPath = seriesPath(samples.map((s, i) => ({ t: times[i], v: s.s })), t0, t1, PLOT_W, PLOT_H, maxGap)
  const tPath = seriesPath(samples.map((s, i) => ({ t: times[i], v: s.t })), t0, t1, PLOT_W, PLOT_H, maxGap)
  const xOf = (t: number) => PAD_L + ((t - t0) / (t1 - t0)) * PLOT_W
  const yOf = (v: number) => PAD_T + (1 - Math.max(0, Math.min(1, v))) * PLOT_H

  const dayTicks: number[] = []
  for (let h = 0; h <= tuning.windowHours + 1e-9; h += 24) dayTicks.push(t1 - h * 3_600_000)

  const sameLine = Math.abs(tuning.triggerIndex - tuning.turbulenceLine) < 0.005
  const onMove = (e: ReactMouseEvent<SVGSVGElement>) => {
    const rect = svgRef.current?.getBoundingClientRect()
    if (!rect || rect.width === 0 || times.length === 0) return
    const x = ((e.clientX - rect.left) / rect.width) * CHART_W
    const t = t0 + ((x - PAD_L) / PLOT_W) * (t1 - t0)
    setHover(nearestIndex(times, t))
  }
  const hs: ShockSampleDto | null = hover >= 0 && hover < samples.length ? samples[hover] : null

  return (
    <div className="shock-chart">
      <div className="shock-legend">
        <span><i className="shock-key shock-key-s" />Stagnation S {fmt2(shocks.latest?.s)}</span>
        <span><i className="shock-key shock-key-t" />Turbulence T {fmt2(shocks.latest?.t)}</span>
      </div>
      <div className="shock-chart-wrap">
        <svg ref={svgRef} viewBox={`0 0 ${CHART_W} ${CHART_H}`} className="shock-svg"
             onMouseMove={onMove} onMouseLeave={() => setHover(-1)}
             role="img" aria-label="Stagnation and turbulence index over the sample window">
          {[0, 0.5, 1].map(v => (
            <g key={v}>
              <line x1={PAD_L} x2={PAD_L + PLOT_W} y1={yOf(v)} y2={yOf(v)} className="shock-grid" />
              <text x={PAD_L - 4} y={yOf(v) + 3} className="shock-axis" textAnchor="end">{v.toFixed(1)}</text>
            </g>
          ))}
          {dayTicks.map((t, i) => (
            <text key={t} x={xOf(t)} y={CHART_H - 6} className="shock-axis"
                  textAnchor={i === 0 ? 'end' : i === dayTicks.length - 1 ? 'start' : 'middle'}>
              {i === 0 ? 'latest' : `-${i * 24}h`}
            </text>
          ))}
          <line x1={PAD_L} x2={PAD_L + PLOT_W} y1={yOf(tuning.triggerIndex)} y2={yOf(tuning.triggerIndex)} className="shock-threshold" />
          <text x={PAD_L + 4} y={yOf(tuning.triggerIndex) - 3} className="shock-axis">
            {sameLine ? `trigger / turbulence line ${fmt2(tuning.triggerIndex)}` : `trigger ${fmt2(tuning.triggerIndex)}`}
          </text>
          {!sameLine && (
            <>
              <line x1={PAD_L} x2={PAD_L + PLOT_W} y1={yOf(tuning.turbulenceLine)} y2={yOf(tuning.turbulenceLine)} className="shock-threshold" />
              <text x={PAD_L + 4} y={yOf(tuning.turbulenceLine) - 3} className="shock-axis">turbulence line {fmt2(tuning.turbulenceLine)}</text>
            </>
          )}
          <g transform={`translate(${PAD_L},${PAD_T})`}>
            <path d={tPath} className="shock-line shock-line-t" />
            <path d={sPath} className="shock-line shock-line-s" />
          </g>
          {hs && (
            <g>
              <line x1={xOf(times[hover])} x2={xOf(times[hover])} y1={PAD_T} y2={PAD_T + PLOT_H} className="shock-crosshair" />
              <circle cx={xOf(times[hover])} cy={yOf(hs.t)} r={4} className="shock-dot shock-dot-t" />
              {hs.s !== null && <circle cx={xOf(times[hover])} cy={yOf(hs.s)} r={4} className="shock-dot shock-dot-s" />}
            </g>
          )}
          {/* Hit area wider than the marks: the whole plot answers the pointer. */}
          <rect x={PAD_L} y={PAD_T} width={PLOT_W} height={PLOT_H} fill="transparent" />
        </svg>
        {hs && (
          <div className="shock-tooltip"
               style={{ left: `${(xOf(times[hover]) / CHART_W) * 100}%`,
                        transform: xOf(times[hover]) > CHART_W * 0.7 ? 'translateX(-105%)' : 'translateX(8px)' }}>
            <div>{formatWhen(hs.utc)}</div>
            <div><i className="shock-key shock-key-s" />S {fmt2(hs.s)}</div>
            <div><i className="shock-key shock-key-t" />T {fmt2(hs.t)}</div>
          </div>
        )}
      </div>
      {samples.length === 0 && <div className="empty-msg">No beat sampled yet.</div>}
    </div>
  )
}

function StillnessBar({ value }: { value: number | null }) {
  if (value === null) return <span className="kv-sub">not read</span>
  return (
    <span className="shock-still">
      <span className="perf-bar"><i style={{ width: `${Math.max(0, Math.min(1, value)) * 100}%` }} /></span>
      {value.toFixed(2)}
    </span>
  )
}

function IndicatorTable({ indicators, latest }: { indicators: ShockIndicatorDto[]; latest: ShockSampleDto | null }) {
  return (
    <>
      <table className="data-table">
        <thead>
          <tr><th>Indicator</th><th>Key</th><th>Weight</th><th>Stillness</th></tr>
        </thead>
        <tbody>
          {indicators.map(i => (
            <tr key={i.key}>
              <td>{i.name}</td>
              <td className="news-key">{i.key}</td>
              <td>{i.weight.toFixed(2)}</td>
              <td><StillnessBar value={i.stillness} /></td>
            </tr>
          ))}
        </tbody>
      </table>
      {latest && (
        <div className="event-meta shock-raw">
          <span>owner changes {latest.changes ?? '-'}</span>
          <span>nodes {latest.nodes}</span>
          <span>standing moved {latest.moved === null ? '-' : latest.moved.toFixed(4)}</span>
          <span>crossings {latest.crossings}</span>
          <span>dormancies {latest.dormancies}</span>
          <span>factions {latest.factions}</span>
        </div>
      )}
    </>
  )
}

function Subjects({ subjects }: { subjects: string[] }) {
  return <>{subjects.length > 0 ? subjects.join(', ') : 'world'}</>
}

function ProjectionCell({ projection }: { projection: ShockActiveDto['projection'] }) {
  const parts = projectionParts(projection)
  if (parts.length === 0) return <span className="kv-sub">-</span>
  return (
    <span className="shock-projection">
      {parts.join(' · ')}
      {projection?.breakerUtc ? ` at ${formatWhen(projection.breakerUtc)}` : ''}
    </span>
  )
}

function ActiveTable({ shocks }: { shocks: ShocksSnapshotDto }) {
  if (shocks.active.length === 0)
    return <div className="empty-msg">No shock running or brewing.</div>
  return (
    <table className="data-table">
      <thead>
        <tr>
          <th>#</th><th>Kind</th><th>Subjects</th><th>Phase</th><th>Brew</th><th>Onset</th>
          <th>Plateau</th><th>Decay</th><th>End</th><th>Mag</th><th>Lev</th><th>Cause</th><th>Projection</th>
        </tr>
      </thead>
      <tbody>
        {shocks.active.map(a => (
          <tr key={a.id}>
            <td>{a.id}</td>
            <td>{a.kind} <DryMark dry={a.dry} /></td>
            <td><Subjects subjects={a.subjects} />{a.scope ? <div className="kv-sub news-key">{a.scope}</div> : null}</td>
            <td>
              {a.phase}
              <div className="kv-sub">{nextTransition(a, shocks.at) ?? 'past end'}</div>
            </td>
            <td>{formatWhen(a.brewUtc)}</td>
            <td>{formatWhen(a.onsetUtc)}</td>
            <td>{formatWhen(a.plateauUtc)}</td>
            <td>{formatWhen(a.decayUtc)}</td>
            <td>{formatWhen(a.endUtc)}</td>
            <td>{a.magnitude.toFixed(2)}</td>
            <td>{a.leverage.toFixed(2)}</td>
            <td className="news-key">
              {a.cause ?? '-'}
              {(a.grants > 0 || a.acts > 0) && <div className="kv-sub">grants {a.grants} · acts {a.acts}</div>}
            </td>
            <td><ProjectionCell projection={a.projection} /></td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}

function HistoryTable({ history }: { history: ShockHistoryDto[] }) {
  if (history.length === 0)
    return <div className="empty-msg">No shock has ended yet.</div>
  return (
    <table className="data-table">
      <thead>
        <tr>
          <th>#</th><th>Kind</th><th>Subjects</th><th>Start</th><th>End</th><th>Lasted</th>
          <th>Reason</th><th>Mag</th><th>Cause</th><th>Projection</th>
        </tr>
      </thead>
      <tbody>
        {history.map(h => (
          <tr key={h.id}>
            <td>{h.id}</td>
            <td>{h.kind} <DryMark dry={h.dry} /></td>
            <td><Subjects subjects={h.subjects} />{h.scope ? <div className="kv-sub news-key">{h.scope}</div> : null}</td>
            <td>{formatWhen(h.startUtc)}</td>
            <td>{formatWhen(h.endUtc)}</td>
            <td>{formatSpan(h.startUtc, h.endUtc)}</td>
            <td>{h.reason ?? '-'}</td>
            <td>{h.magnitude.toFixed(2)}</td>
            <td className="news-key">{h.cause ?? '-'}</td>
            <td><ProjectionCell projection={h.projection} /></td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}

function SamplesTable({ samples }: { samples: ShockSampleDto[] }) {
  const rows = [...samples].reverse()
  return (
    <details className="shock-samples">
      <summary>Samples as a table ({samples.length}, newest first)</summary>
      <table className="data-table">
        <thead>
          <tr>
            <th>Time</th><th>S</th><th>T</th><th>churn</th><th>conc</th><th>mobility</th><th>standing</th>
            <th>entropy</th><th>bank</th><th>changes</th><th>crossings</th><th>dormancies</th>
          </tr>
        </thead>
        <tbody>
          {rows.map(s => (
            <tr key={s.utc}>
              <td>{formatWhen(s.utc)}</td>
              <td>{fmt2(s.s)}</td>
              <td>{fmt2(s.t)}</td>
              <td>{fmt2(s.churn)}</td>
              <td>{fmt2(s.conc)}</td>
              <td>{fmt2(s.mobility)}</td>
              <td>{fmt2(s.standing)}</td>
              <td>{fmt2(s.entropy)}</td>
              <td>{fmt2(s.bank)}</td>
              <td>{s.changes ?? '-'}</td>
              <td>{s.crossings}</td>
              <td>{s.dormancies}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </details>
  )
}

/** Everything the view draws from one snapshot; no fetching, so it renders on the server in tests. */
export function ShocksPanels({ shocks }: { shocks: ShocksSnapshotDto }) {
  const brewing = shocks.active.filter(a => a.phase === 'Brewing').length
  const last = shocks.latest
  return (
    <>
      {shocks.readError && <div className="news-error">{shocks.readError}</div>}
      {!shocks.filePresent && <div className="empty-msg">No shocks.json yet: the engine has not saved. It reads as dry with an empty window.</div>}
      <ModeBanner shocks={shocks} />

      <div className="bank-grid">
        <section className="bank-section">
          <div className="section-title">Engine</div>
          <div className="kv-list">
            <div className="kv-row">
              <span className="kv-label">Tension</span>
              <span className="kv-value">{shocks.tension.toFixed(3)}<span className="kv-sub"> of 1 shock</span></span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Active / brewing</span>
              <span className="kv-value">{shocks.active.length - brewing} / {brewing}<span className="kv-sub"> max {shocks.tuning.maxActive}</span></span>
            </div>
            <div className="kv-row">
              <span className="kv-label">History</span>
              <span className="kv-value">{shocks.history.length}<span className="kv-sub"> of {shocks.tuning.historyCap}</span></span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Running since</span>
              <span className="kv-value">{formatWhen(shocks.startedUtc)}</span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Modifiers armed</span>
              <span className="kv-value">{formatWhen(shocks.armedUtc)}</span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Bank in hold since</span>
              <span className="kv-value">{formatWhen(shocks.bankHoldSinceUtc)}</span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Seed / last id</span>
              <span className="kv-value">{shocks.seed} / {shocks.seq}</span>
            </div>
          </div>
        </section>

        <section className="bank-section">
          <div className="section-title">Index now</div>
          <div className="bank-metric-grid">
            <div className="bank-metric">
              <div className="bank-metric-label">Stagnation S</div>
              <div className="bank-metric-value">{fmt2(last?.s)}</div>
              <div className="kv-sub">trigger {fmt2(shocks.tuning.triggerIndex)}</div>
            </div>
            <div className="bank-metric">
              <div className="bank-metric-label">Turbulence T</div>
              <div className="bank-metric-value">{fmt2(last?.t)}</div>
              <div className="kv-sub">line {fmt2(shocks.tuning.turbulenceLine)}</div>
            </div>
          </div>
          <div className="kv-list">
            <div className="kv-row">
              <span className="kv-label">Window</span>
              <span className="kv-value">
                {shocks.samples.length} / {shocks.tuning.sampleCap} beats
                <span className="kv-sub"> {shocks.tuning.windowHours}h at {shocks.tuning.beatMinutes}m</span>
              </span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Last beat</span>
              <span className="kv-value">{last ? `${formatWhen(last.utc)} (${formatSpan(last.utc, shocks.at)} ago)` : '-'}</span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Share marks / tallied factions</span>
              <span className="kv-value">{shocks.shareMarks} / {shocks.talliedFactions}</span>
            </div>
          </div>
        </section>
      </div>

      <section className="bank-section">
        <div className="section-title">Index over the window</div>
        <IndexChart shocks={shocks} />
        <SamplesTable samples={shocks.samples} />
      </section>

      <section className="bank-section">
        <div className="section-title">Indicators (newest beat)</div>
        <IndicatorTable indicators={shocks.indicators} latest={last} />
      </section>

      <section className="bank-section">
        <div className="section-title">Active and brewing ({shocks.active.length})</div>
        <ActiveTable shocks={shocks} />
      </section>

      <section className="bank-section">
        <div className="section-title">History ({shocks.history.length}, newest first)</div>
        <HistoryTable history={shocks.history} />
      </section>
    </>
  )
}

export default function ShocksView() {
  const [shocks, setShocks] = useState<ShocksSnapshotDto | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let live = true
    const load = () => fetchShocks()
      .then(s => { if (live) { setShocks(s); setError(null) } })
      .catch(e => { if (live) setError(String(e?.message ?? e)) })
    load()
    const t = setInterval(load, POLL_MS)
    return () => { live = false; clearInterval(t) }
  }, [])

  if (!shocks) {
    return <div className="bank-view-empty">{error ? `Shocks unavailable: ${error}` : 'Loading shocks...'}</div>
  }

  return (
    <div className="bank-view">
      {error && <div className="news-error">Last poll failed: {error}</div>}
      <ShocksPanels shocks={shocks} />
    </div>
  )
}
