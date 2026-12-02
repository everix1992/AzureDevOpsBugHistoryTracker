import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router'
import { describe, expect, it, vi } from 'vitest'
import type { ComparisonRow, MetricsResult, Note, PersonDto, Sprint, SprintPoint } from '../api/types'
import type { TrendRow } from '../metrics'
import { fakeApi, type FakeCall, type FakeRoute } from '../test/fakeApi'
import MetricsPage from './MetricsPage'

// jsdom has no layout, so the chart itself is replaced by a stand-in that keeps the rows it was given.
const chart = vi.hoisted(() => ({ data: null as TrendRow[] | null }))
vi.mock('recharts', async (importOriginal) => {
  const actual = await importOriginal<typeof import('recharts')>()
  return {
    ...actual,
    LineChart: ({ data }: { data?: TrendRow[] }) => {
      chart.data = data ?? null
      return <div data-testid="trend-chart" />
    },
  }
})

const DEV_A = 'dev-a'
const DEV_B = 'dev-b'

function person(key: string, displayName: string, overrides: Partial<PersonDto> = {}): PersonDto {
  return { key, displayName, isDeveloper: true, isActive: true, isMe: key === DEV_A, seenInDevelopment: true, ...overrides }
}

const PEOPLE = [
  person(DEV_A, 'Developer A'),
  person(DEV_B, 'Developer B'),
  person('dev-c', 'Developer C', { isActive: false }),
  person('tester', 'Tester', { isDeveloper: false }),
]

const SPRINTS: Sprint[] = [1, 2, 3, 4].map((n) => ({
  iterationId: 100 + n,
  path: `Demo\\Sprint ${n}`,
  name: `Sprint ${n}`,
  start: `2026-0${n + 5}-01`,
  finish: `2026-0${n + 5}-14`,
}))

function points(bugs: number[], rolling: (number | null)[]): SprintPoint[] {
  return bugs.map((b, i) => ({ sprintId: 101 + i, bugs: b, rolling3: rolling[i] }))
}

function row(key: string, name: string, overrides: Partial<ComparisonRow> = {}): ComparisonRow {
  return { developerKey: key, displayName: name, isMe: key === DEV_A, bugs: 0, reviewedBugs: 0, beforeTracking: 0, ...overrides }
}

function metrics(overrides: Partial<MetricsResult> = {}): MetricsResult {
  return {
    sprints: SPRINTS.map((s, i) => ({
      sprintId: s.iterationId,
      name: s.name,
      start: s.start,
      finish: s.finish,
      provisional: i === 3,
    })),
    series: [
      { developerKey: DEV_A, displayName: 'Developer A', isMe: true, points: points([1, 2, 3, 1.5], [null, null, 2, 2.17]) },
      { developerKey: DEV_B, displayName: 'Developer B', isMe: false, points: points([0, 1, 1, 0], [null, null, 0.67, 0.67]) },
    ],
    teamMedian: points([0.5, 1.5, 2, 0.75], [null, null, 1.33, 1.42]),
    comparison: [row(DEV_A, 'Developer A', { bugs: 6, reviewedBugs: 2 }), row(DEV_B, 'Developer B', { bugs: 2 })],
    medianBugs: 4,
    coverage: SPRINTS.map((s) => ({ sprintId: s.iterationId, attributed: 3, awaitingReview: 1, noDeveloperCause: 0, outOfScope: 2 })),
    noSprintBugs: 0,
    awaitingReview: 38,
    lag: { bugs: 40, medianDays: 12, p80Days: 45, unknownLagBugs: 0 },
    sprintsHiddenAsTooYoung: 0,
    ...overrides,
  }
}

const EMPTY: MetricsResult = {
  sprints: [],
  series: [],
  teamMedian: [],
  comparison: [],
  medianBugs: 0,
  coverage: [],
  noSprintBugs: 0,
  awaitingReview: 0,
  lag: { bugs: 0, medianDays: null, p80Days: null, unknownLagBugs: 0 },
  sprintsHiddenAsTooYoung: 0,
}

function routes(overrides: Record<string, FakeRoute> = {}): Record<string, FakeRoute> {
  return {
    'GET /api/metrics': metrics(),
    'GET /api/people': PEOPLE,
    'GET /api/sprints': SPRINTS,
    'GET /api/notes': [] as Note[],
    ...overrides,
  }
}

function renderPage() {
  return render(
    <MemoryRouter>
      <MetricsPage />
    </MemoryRouter>,
  )
}

const trendSection = () => screen.getByRole('region', { name: /bugs caused per sprint/i })
const comparisonSection = () => screen.getByRole('region', { name: 'Comparison' })
const coverageSection = () => screen.getByRole('region', { name: 'Coverage' })

async function loaded() {
  await screen.findByTestId('trend-chart')
}

describe('MetricsPage', () => {
  it('filters build the query', async () => {
    const api = fakeApi(routes())
    const user = userEvent.setup()
    renderPage()
    await loaded()

    await user.click(screen.getByRole('radio', { name: 'Automatic only' }))
    await user.click(screen.getByRole('checkbox', { name: /^Developer A/ }))
    await user.click(screen.getByRole('checkbox', { name: /^Developer B/ }))
    await user.type(screen.getByLabelText('Follow-up window'), '60')

    await waitFor(() => {
      const urls = api.callsTo('GET', '/api/metrics').map((c) => decodeURIComponent(c.url))
      expect(urls.at(-1)).toBe('/api/metrics?developers=dev-a,dev-b&filter=AutomaticOnly&followUpDays=60')
    })
  })

  it('sends no filter, follow-up window or inactive flag by default', async () => {
    const api = fakeApi(routes())
    renderPage()
    await loaded()

    expect(api.callsTo('GET', '/api/metrics').map((c) => c.url)).toEqual(['/api/metrics'])
    expect(screen.getByRole('radio', { name: 'All' })).toBeChecked()
    expect(screen.getByLabelText('Follow-up window')).toHaveValue(null)
  })

  it('follow-up control shows lag guidance', async () => {
    fakeApi(routes())
    renderPage()
    await loaded()

    const guidance = screen.getByText(/Bugs usually turn up/)
    expect(guidance).toHaveTextContent('12 days')
    expect(guidance).toHaveTextContent('45 days')
  })

  it('follow-up control says when there is not enough lag data', async () => {
    fakeApi(routes({ 'GET /api/metrics': metrics({ lag: { bugs: 0, medianDays: null, p80Days: null, unknownLagBugs: 0 } }) }))
    renderPage()
    await loaded()

    expect(screen.getByText(/not enough data yet/)).toBeInTheDocument()
    expect(screen.queryByText(/Bugs usually turn up/)).not.toBeInTheDocument()
  })

  it('hidden sprints are reported', async () => {
    fakeApi(routes({ 'GET /api/metrics': metrics({ sprintsHiddenAsTooYoung: 3 }) }))
    renderPage()
    await loaded()

    expect(screen.getByText(/3 recent sprints hidden/)).toBeInTheDocument()
  })

  it('awaiting review count is shown', async () => {
    fakeApi(routes())
    renderPage()
    await loaded()

    const note = within(trendSection()).getByText(/awaiting review/)
    expect(note).toHaveTextContent('38')
  })

  it('counts are labelled as minimums', async () => {
    fakeApi(routes())
    renderPage()
    await loaded()

    expect(within(trendSection()).getByRole('heading', { level: 2 })).toHaveTextContent('at least')
  })

  it('no-sprint total appears only when non-zero', async () => {
    fakeApi(routes())
    const view = renderPage()
    await loaded()
    expect(screen.queryByText(/no sprint/)).not.toBeInTheDocument()
    view.unmount()

    fakeApi(routes({ 'GET /api/metrics': metrics({ noSprintBugs: 1.5 }) }))
    renderPage()
    await loaded()
    expect(screen.getByText(/no sprint/)).toHaveTextContent('1.5')
  })

  it('comparison shows reviewed counts', async () => {
    fakeApi(routes())
    renderPage()
    await loaded()

    const rowA = within(comparisonSection()).getByRole('row', { name: /Developer A/ })
    expect(within(rowA).getByText('6')).toBeInTheDocument()
    expect(within(rowA).getByText('2 from review')).toBeInTheDocument()
  })

  it('rolling toggle switches the series values', async () => {
    fakeApi(routes())
    const user = userEvent.setup()
    renderPage()
    await loaded()

    const valuesOf = (key: string) => (chart.data ?? []).map((r) => r.values[key])
    expect(valuesOf(DEV_A)).toEqual([1, 2, 3, 1.5])
    expect((chart.data ?? []).map((r) => r.median)).toEqual([0.5, 1.5, 2, 0.75])

    await user.click(screen.getByRole('checkbox', { name: /rolling average/i }))

    expect(valuesOf(DEV_A)).toEqual([null, null, 2, 2.17])
    expect(valuesOf(DEV_B)).toEqual([null, null, 0.67, 0.67])
    expect((chart.data ?? []).map((r) => r.median)).toEqual([null, null, 1.33, 1.42])
  })

  it('comparison shows the median row', async () => {
    fakeApi(routes())
    renderPage()
    await loaded()

    const median = within(comparisonSection()).getByRole('row', { name: /Team median/ })
    expect(within(median).getByText('4')).toBeInTheDocument()
  })

  it('comparison shows before-tracking only when non-zero', async () => {
    fakeApi(routes())
    const view = renderPage()
    await loaded()
    expect(within(comparisonSection()).queryByRole('columnheader', { name: /before tracking/i })).not.toBeInTheDocument()
    view.unmount()

    fakeApi(
      routes({
        'GET /api/metrics': metrics({
          comparison: [row(DEV_A, 'Developer A', { bugs: 6, beforeTracking: 3 }), row(DEV_B, 'Developer B', { bugs: 2 })],
        }),
      }),
    )
    renderPage()
    await loaded()
    expect(within(comparisonSection()).getByRole('columnheader', { name: /before tracking/i })).toBeInTheDocument()
    expect(within(comparisonSection()).getByRole('row', { name: /Developer A/ })).toHaveTextContent('3')
  })

  it('coverage caption explains the anchor', async () => {
    fakeApi(routes())
    renderPage()
    await loaded()

    const caption = within(coverageSection()).getByRole('table').querySelector('caption')
    expect(caption).toHaveTextContent(/found/)
    expect(caption).toHaveTextContent(/caused/)
  })

  it('provisional sprints are labelled', async () => {
    fakeApi(routes())
    const view = renderPage()
    await loaded()
    expect(within(trendSection()).getByText(/bugs still arriving/)).toBeInTheDocument()
    view.unmount()

    fakeApi(
      routes({
        'GET /api/metrics': metrics({ sprints: metrics().sprints.map((s) => ({ ...s, provisional: false })) }),
      }),
    )
    renderPage()
    await loaded()
    expect(screen.queryByText(/bugs still arriving/)).not.toBeInTheDocument()
  })

  it('notes can be added', async () => {
    const api = fakeApi(
      routes({
        'POST /api/notes': (call: FakeCall) => ({ status: 201, body: { id: 7, ...(call.body as object) } }),
      }),
    )
    const user = userEvent.setup()
    renderPage()
    await loaded()

    const panel = screen.getByRole('region', { name: 'Notes' })
    const date = within(panel).getByLabelText('Date')
    await user.clear(date)
    await user.type(date, '2026-07-03')
    await user.type(within(panel).getByLabelText('Note'), 'Started writing tests first')
    await user.click(within(panel).getByRole('button', { name: 'Add note' }))

    expect(await within(panel).findByText('Started writing tests first')).toBeInTheDocument()
    const posts = api.callsTo('POST', '/api/notes')
    expect(posts).toHaveLength(1)
    expect(posts[0].body).toEqual({ date: '2026-07-03', text: 'Started writing tests first' })
    expect(posts[0].headers['X-BugTracker']).toBe('1')
  })

  it('notes can be deleted', async () => {
    const api = fakeApi(
      routes({
        'GET /api/notes': [{ id: 3, date: '2026-07-03', text: 'Switched editor' }],
        'DELETE /api/notes/3': { status: 204 },
      }),
    )
    const user = userEvent.setup()
    renderPage()
    await loaded()

    const panel = screen.getByRole('region', { name: 'Notes' })
    await user.click(await within(panel).findByRole('button', { name: /Delete/ }))

    await waitFor(() => expect(within(panel).queryByText('Switched editor')).not.toBeInTheDocument())
    expect(api.callsTo('DELETE', '/api/notes/3')).toHaveLength(1)
  })

  it('empty result shows empty states', async () => {
    fakeApi(routes({ 'GET /api/metrics': EMPTY }))
    renderPage()

    expect(await within(trendSection()).findByText('No sprints to show yet')).toBeInTheDocument()
    expect(screen.queryByTestId('trend-chart')).not.toBeInTheDocument()
    expect(within(comparisonSection()).queryByRole('table')).not.toBeInTheDocument()
    expect(within(coverageSection()).queryByRole('table')).not.toBeInTheDocument()
  })

  it('a note between two shown sprints is marked, not listed as outside', async () => {
    fakeApi(routes({ 'GET /api/notes': [{ id: 4, date: '2026-07-20', text: 'Switched editor' }] }))
    renderPage()
    await loaded()

    const text = await within(screen.getByRole('region', { name: 'Notes' })).findByText('Switched editor')
    const item = text.closest('li')
    expect(item).toHaveTextContent('1')
    expect(item?.querySelector('[title="Outside the sprints shown"]')).toBeNull()
  })

  it('the median is relabelled when developers are chosen', async () => {
    fakeApi(routes())
    const user = userEvent.setup()
    renderPage()
    await loaded()
    expect(within(trendSection()).getByRole('list', { name: 'Legend' })).toHaveTextContent('Team median')

    await user.click(screen.getByRole('checkbox', { name: /^Developer A/ }))
    await user.click(screen.getByRole('checkbox', { name: /^Developer B/ }))

    const legend = within(trendSection()).getByRole('list', { name: 'Legend' })
    await waitFor(() => expect(legend).toHaveTextContent('Median of chosen developers'))
    expect(legend).not.toHaveTextContent('Team median')
    expect(within(trendSection()).getByRole('columnheader', { name: 'Median of chosen developers' })).toBeInTheDocument()
    expect(within(comparisonSection()).getByRole('row', { name: /Median of chosen developers/ })).toBeInTheDocument()
    expect(within(comparisonSection()).queryByText('Team median')).not.toBeInTheDocument()
  })

  it('no median is shown for a single developer', async () => {
    const one = metrics()
    fakeApi(
      routes({
        'GET /api/metrics': (call: FakeCall) => ({
          body: call.url.includes('developers')
            ? { ...one, series: one.series.slice(0, 1), comparison: one.comparison.slice(0, 1), medianBugs: 6 }
            : one,
        }),
      }),
    )
    const user = userEvent.setup()
    renderPage()
    await loaded()

    await user.click(screen.getByRole('checkbox', { name: /^Developer A/ }))

    await waitFor(() => expect(within(comparisonSection()).getAllByRole('row')).toHaveLength(2))
    expect(within(comparisonSection()).queryByText(/median/i)).not.toBeInTheDocument()
    expect(within(trendSection()).getByRole('list', { name: 'Legend' })).not.toHaveTextContent(/median/i)
    expect(within(trendSection()).queryByRole('columnheader', { name: /median/i })).not.toBeInTheDocument()
  })

  it('a failed people load shows an error, not an empty developer list', async () => {
    fakeApi(routes({ 'GET /api/people': () => ({ status: 500, body: { error: 'The database is locked.' } }) }))
    renderPage()
    await loaded()

    const filters = screen.getByRole('group', { name: 'Filters' })
    expect(await within(filters).findByText(/The database is locked\./)).toBeInTheDocument()
    expect(within(filters).queryByText('None marked yet')).not.toBeInTheDocument()
  })

  it('a failed sprints load shows an error beside the sprint range', async () => {
    fakeApi(routes({ 'GET /api/sprints': () => ({ status: 500, body: { error: 'The sprint dates could not be read.' } }) }))
    renderPage()
    await loaded()

    const filters = screen.getByRole('group', { name: 'Filters' })
    expect(await within(filters).findByText(/The sprint dates could not be read\./)).toBeInTheDocument()
  })

  it('an empty sprint range says so instead of waiting for a scan', async () => {
    const api = fakeApi(
      routes({
        'GET /api/metrics': (call: FakeCall) => ({ body: call.url.includes('fromSprintId') ? EMPTY : metrics() }),
      }),
    )
    const user = userEvent.setup()
    renderPage()
    await loaded()

    await user.selectOptions(screen.getByLabelText('From sprint'), 'Sprint 4')
    await user.selectOptions(screen.getByLabelText('To sprint'), 'Sprint 1')

    expect(await within(trendSection()).findByText(/No sprint falls in the chosen range/)).toBeInTheDocument()
    expect(within(trendSection()).queryByText(/once the tracking start date/)).not.toBeInTheDocument()
    expect(api.callsTo('GET', '/api/metrics').at(-1)?.url).toBe('/api/metrics?fromSprintId=104&toSprintId=101')
  })
})
