/** Geometry and text for the Shocks view, kept free of React so the node tests can load it alone. */

export interface SeriesPoint {
  /** Milliseconds since the epoch. */
  t: number
  /** 0..1, or null where the value could not be read. */
  v: number | null
}

/** The chart's x domain: the configured window ending at the newest sample (or `at` with none), so a
 *  window still filling up shows as a line that starts part-way across. */
export function windowDomain(sampleTimes: number[], atMs: number, windowHours: number): [number, number] {
  const end = sampleTimes.length > 0 ? sampleTimes[sampleTimes.length - 1] : atMs
  const span = Math.max(1, windowHours) * 3_600_000
  return [end - span, end]
}

/**
 * An SVG path for one series over [t0, t1] x [0, 1], drawn into width x height with y growing down.
 * The line breaks at a missing value and at a gap longer than `maxGapMs` between samples (a restart
 * that lost beats), so a hole in the record never reads as a straight interpolation.
 */
export function seriesPath(
  points: SeriesPoint[], t0: number, t1: number, width: number, height: number, maxGapMs: number,
): string {
  const span = t1 - t0
  if (span <= 0) return ''
  const parts: string[] = []
  let penDown = false
  let lastT = Number.NaN
  for (const p of points) {
    if (p.v === null || !isFinite(p.v) || p.t < t0 || p.t > t1) { penDown = false; continue }
    if (penDown && p.t - lastT > maxGapMs) penDown = false
    const x = ((p.t - t0) / span) * width
    const y = (1 - clamp01(p.v)) * height
    parts.push(`${penDown ? 'L' : 'M'}${x.toFixed(1)},${y.toFixed(1)}`)
    penDown = true
    lastT = p.t
  }
  return parts.join(' ')
}

/** Index of the sample nearest to `t`; -1 for an empty list. Times are ascending. */
export function nearestIndex(times: number[], t: number): number {
  if (times.length === 0) return -1
  let lo = 0
  let hi = times.length - 1
  while (hi - lo > 1) {
    const mid = (lo + hi) >> 1
    if (times[mid] <= t) lo = mid
    else hi = mid
  }
  return Math.abs(times[lo] - t) <= Math.abs(times[hi] - t) ? lo : hi
}

export function clamp01(v: number): number {
  return v < 0 ? 0 : v > 1 ? 1 : v
}

/** A 0..1 value with two decimals; `-` for null. */
export function fmt2(v: number | null | undefined): string {
  return v === null || v === undefined || !isFinite(v) ? '-' : v.toFixed(2)
}

/** Hours between two timestamps as an operator reads them: `45m`, `6.5h`, `3.2d`. */
export function formatSpan(fromUtc: string, toUtc: string): string {
  const ms = new Date(toUtc).getTime() - new Date(fromUtc).getTime()
  if (!isFinite(ms)) return '-'
  const mins = Math.abs(ms) / 60_000
  const sign = ms < 0 ? '-' : ''
  if (mins < 60) return `${sign}${Math.round(mins)}m`
  const hours = mins / 60
  if (hours < 48) return `${sign}${hours.toFixed(1)}h`
  return `${sign}${(hours / 24).toFixed(1)}d`
}

interface ProjectionLike {
  modifiers: { channel: string; scope: string | null; peak: number; additive: boolean }[]
  nodes: number
  orePerHour: number
  crossings: number
  hulls: number
  credits: number
  rank: number
  seceding: number
  referenceShift?: number
  targetShift?: number
  minePerHour?: number
  convoys?: number
  foodPerHour?: number
  node?: string | null
  resolved?: string | null
  trait?: string | null
  traitDelta?: number
  holdLossPerDay?: number
  actNodes?: string[] | null
  actTo?: string | null
  actHulls?: number
  actDps?: number
  actMagazines?: number
  settleValue?: number | null
  breaker: string | null
}

function signed(v: number, digits: number): string {
  const text = digits === 0 ? Math.round(v).toLocaleString('en-US') : v.toFixed(digits)
  return `${v > 0 ? '+' : ''}${text}`
}

/** One modifier as `OreYield faction:IMPR x1.60`, or `+0.20` on an additive channel. */
export function modifierText(m: { channel: string; scope: string | null; peak: number; additive: boolean }): string {
  const peak = m.additive ? `${m.peak >= 0 ? '+' : ''}${m.peak.toFixed(2)}` : `x${m.peak.toFixed(2)}`
  return `${m.channel}${m.scope ? ' ' + m.scope : ''} ${peak}`
}

/** The projection's non-zero parts, in the order the design lists them. The breaker's time is left to
 *  the caller, which formats times in local time. */
export function projectionParts(p: ProjectionLike | null | undefined): string[] {
  if (!p) return []
  const out = p.modifiers.map(modifierText)
  if (p.nodes) out.push(`${p.nodes} node${p.nodes === 1 ? '' : 's'}`)
  if (p.orePerHour) out.push(`${p.orePerHour > 0 ? '+' : ''}${Math.round(p.orePerHour).toLocaleString('en-US')} ore/h`)
  if (p.crossings) out.push(`${p.crossings} hostile crossing${p.crossings === 1 ? '' : 's'}`)
  if (p.hulls) out.push(`${p.hulls} hull${p.hulls === 1 ? '' : 's'}`)
  if (p.credits) out.push(`${p.credits.toLocaleString('en-US')} cr`)
  if (p.rank) out.push(`rank ${p.rank}`)
  if (p.node) out.push(`at ${p.node}`)
  if (p.referenceShift) out.push(`${signed(p.referenceShift, 0)} ref units`)
  if (p.targetShift) out.push(`target ${signed(p.targetShift, 0)} cr`)
  if (p.minePerHour) out.push(`${signed(p.minePerHour, 0)} mined/h`)
  if (p.convoys) out.push(`${p.convoys} convoy${p.convoys === 1 ? '' : 's'} exposed`)
  if (p.foodPerHour) out.push(`${signed(p.foodPerHour, 0)} food/h`)
  if (p.trait) out.push(`${p.trait} ${signed(p.traitDelta ?? 0, 2)}`)
  if (p.holdLossPerDay) out.push(`-${p.holdLossPerDay.toFixed(2)} hold/day`)
  if (p.seceding) out.push(`${p.seceding} seceding`)
  if (p.actNodes && p.actNodes.length) out.push(`${p.actNodes.join(', ')} to ${p.actTo ?? '-'}`)
  if (p.actHulls) {
    const n = (v: number | undefined) => Math.round(v ?? 0).toLocaleString('en-US')
    out.push(`taking ${p.actHulls} warship${p.actHulls === 1 ? '' : 's'} (${n(p.actDps)} DPS, ${n(p.actMagazines)} magazines)`)
  }
  if (p.settleValue !== null && p.settleValue !== undefined) out.push(`settles at ${p.settleValue.toFixed(2)}`)
  if (p.resolved) out.push(`resolved ${p.resolved}`)
  if (p.breaker) out.push(`breaker ${p.breaker}`)
  return out
}

/** The next of a shock's phase times after `atUtc`, as `onset in 5.0h`; null when all have passed. */
export function nextTransition(
  shock: { onsetUtc: string; plateauUtc: string | null; decayUtc: string | null; endUtc: string },
  atUtc: string,
): string | null {
  const at = new Date(atUtc).getTime()
  const steps: [string, string | null][] = [
    ['onset', shock.onsetUtc], ['plateau', shock.plateauUtc], ['decay', shock.decayUtc], ['end', shock.endUtc],
  ]
  for (const [name, utc] of steps) {
    if (!utc) continue
    const t = new Date(utc).getTime()
    if (isFinite(t) && t > at) return `${name} in ${formatSpan(atUtc, utc)}`
  }
  return null
}
