const assert = require('node:assert/strict')
const { execFileSync } = require('node:child_process')
const { mkdtempSync, readFileSync, rmSync } = require('node:fs')
const { join, resolve } = require('node:path')
const test = require('node:test')

const React = require('react')
const { renderToStaticMarkup } = require('react-dom/server')

const dashboardRoot = resolve(__dirname, '..')
const tsc = join(dashboardRoot, 'node_modules/.bin/tsc')

// The /api/shocks response from Factions.Api run against a hand-written dry shocks.json: 144 beats
// over 72 h with six lost to a restart, a plateaued ore strike and a brewing fleet windfall (both
// dry), and two history rows. Rendering the panel against the API's own output, not a hand-built
// object, is what proves the two agree about the wire shape.
const SHOCKS = JSON.parse(readFileSync(join(__dirname, 'fixtures/shocks-dry.json'), 'utf8'))

// Compiled inside the package, not in the system temp dir: the emitted modules require react and
// react-dom, which only resolve from a directory under this package's node_modules.
function load() {
  const outputDir = mkdtempSync(join(dashboardRoot, '.test-'))
  try {
    execFileSync(tsc, [
      join(dashboardRoot, 'src/components/ShocksView.tsx'),
      '--module', 'commonjs', '--target', 'es2020', '--jsx', 'react-jsx',
      '--esModuleInterop', '--skipLibCheck',
      '--rootDir', join(dashboardRoot, 'src'), '--outDir', outputDir,
    ], { cwd: dashboardRoot, stdio: 'pipe' })
    return {
      view: require(join(outputDir, 'components/ShocksView.js')),
      fmt: require(join(outputDir, 'shocksFormat.js')),
    }
  } finally {
    rmSync(outputDir, { recursive: true, force: true })
  }
}

const { view, fmt } = load()
const render = shocks => renderToStaticMarkup(React.createElement(view.ShocksPanels, { shocks }))

test('a dry engine says so before anything else', () => {
  const html = render(SHOCKS)
  assert.match(html, /DRY RUN/)
  assert.ok(html.indexOf('DRY RUN') < html.indexOf('Index over the window'), 'the banner leads the view')
  assert.match(html, /modifiers dry/)
  assert.match(html, /grants dry/)
  assert.match(html, /acts dry/)
  assert.equal(html.includes('>ARMED<'), false)
})

test('an armed engine does not read as dry', () => {
  const html = render({ ...SHOCKS, mode: 'armed', dry: false, grantsArmed: true })
  assert.match(html, />ARMED</)
  assert.match(html, /modifiers armed/)
  assert.match(html, /grants armed/)
  assert.match(html, /acts dry/)
  assert.equal(html.includes('DRY RUN'), false)
})

test('the chart draws both series and breaks the line where the restart lost beats', () => {
  const html = render(SHOCKS)
  const paths = [...html.matchAll(/<path d="([^"]*)" class="shock-line shock-line-([st])"/g)]
  assert.equal(paths.length, 2)
  for (const [, d] of paths) {
    // One move to start, one more after the six missing beats.
    assert.equal((d.match(/M/g) || []).length, 2, d.slice(0, 80))
  }
  assert.match(html, /trigger \/ turbulence line 0\.60/)
})

test('every indicator is listed, and an unread one says so instead of showing 0', () => {
  const html = render(SHOCKS)
  for (const key of ['churn', 'conc', 'mobility', 'standing', 'entropy', 'bank', 'price'])
    assert.match(html, new RegExp(`>${key}<`))
  assert.equal((html.match(/not read/g) || []).length, 2) // standing and price
})

test('active, brewing and past shocks carry their dry mark, phase and projection', () => {
  const html = render(SHOCKS)
  assert.match(html, /OreStrike/)
  assert.match(html, /FleetWindfall/)
  assert.match(html, /Plateau/)
  assert.match(html, /Brewing/)
  // Two active and two past, all dry.
  assert.equal((html.match(/>DRY</g) || []).length, 4)
  assert.match(html, /OreYield faction:IMPR x1\.60/)
  assert.match(html, /StandingBias pair:IMPR&gt;UVCO -0\.20/)
  assert.match(html, /3 hulls · rank 4/)
  assert.match(html, /breaker floor/)
  assert.match(html, /expired/)
  assert.match(html, /pirate_strength=0\.21/)
})

test('a projection names what each family would move, the acts and where they go', () => {
  const base = { modifiers: [], nodes: 0, orePerHour: 0, crossings: 0, hulls: 0, credits: 0, rank: 0, seceding: 0, breaker: null }
  assert.deepEqual(fmt.projectionParts({
    ...base, referenceShift: -40, targetShift: 250000, minePerHour: 12.4, convoys: 1, foodPerHour: -3,
    node: 'N-7', holdLossPerDay: 0.05, resolved: 'relief',
  }), ['at N-7', '-40 ref units', 'target +250,000 cr', '+12 mined/h', '1 convoy exposed', '-3 food/h', '-0.05 hold/day', 'resolved relief'])
  assert.deepEqual(fmt.projectionParts({ ...base, seceding: 2, actNodes: ['N-1', 'N-2'], actTo: 'UNKN' }),
    ['2 seceding', 'N-1, N-2 to UNKN'])
  assert.deepEqual(fmt.projectionParts({ ...base, nodes: 1, actNodes: ['N-1'], actTo: 'SPRT', actHulls: 2, actDps: 12000, actMagazines: 340 }),
    ['1 node', 'N-1 to SPRT', 'taking 2 warships (12,000 DPS, 340 magazines)'])
  assert.deepEqual(fmt.projectionParts({ ...base, trait: 'aggression', traitDelta: -0.1, settleValue: 0.35 }),
    ['aggression -0.10', 'settles at 0.35'])
  // Fields the API leaves at their defaults add nothing.
  assert.deepEqual(fmt.projectionParts({ ...base, actNodes: null, actTo: null, settleValue: null, node: null }), [])
})

test('an absent file renders an empty, dry view rather than failing', () => {
  const empty = {
    ...SHOCKS, filePresent: false, seq: 0, seed: 0, tension: 0, latest: null, samples: [],
    active: [], history: [], startedUtc: null, bankHoldSinceUtc: null,
    indicators: SHOCKS.indicators.map(i => ({ ...i, stillness: null })),
  }
  const html = render(empty)
  assert.match(html, /No shocks\.json yet/)
  assert.match(html, /DRY RUN/)
  assert.match(html, /No beat sampled yet/)
  assert.match(html, /No shock running or brewing/)
  assert.match(html, /No shock has ended yet/)
})

test('seriesPath breaks at a null and at a long gap, and clamps to the plot', () => {
  const pts = [
    { t: 0, v: 0 }, { t: 10, v: 1 }, { t: 20, v: null }, { t: 30, v: 0.5 }, { t: 40, v: 2 }, { t: 100, v: 0.5 },
  ]
  const d = fmt.seriesPath(pts, 0, 100, 100, 10, 15)
  assert.equal(d, 'M0.0,10.0 L10.0,0.0 M30.0,5.0 L40.0,0.0 M100.0,5.0')
})

test('nearestIndex and the window domain', () => {
  assert.equal(fmt.nearestIndex([], 5), -1)
  assert.equal(fmt.nearestIndex([0, 10, 20], 14), 1)
  assert.equal(fmt.nearestIndex([0, 10, 20], 16), 2)
  assert.equal(fmt.nearestIndex([0, 10, 20], -5), 0)
  assert.deepEqual(fmt.windowDomain([5_000, 7_200_000], 0, 2), [0, 7_200_000])
  assert.deepEqual(fmt.windowDomain([], 3_600_000, 1), [0, 3_600_000])
})

test('nextTransition names the next phase time after now', () => {
  const s = { onsetUtc: '2026-12-09T17:00:00Z', plateauUtc: null, decayUtc: null, endUtc: '2026-12-11T12:00:00Z' }
  assert.equal(fmt.nextTransition(s, '2026-12-09T12:00:00Z'), 'onset in 5.0h')
  assert.equal(fmt.nextTransition(s, '2026-12-10T12:00:00Z'), 'end in 24.0h')
  assert.equal(fmt.nextTransition(s, '2026-12-12T12:00:00Z'), null)
})
