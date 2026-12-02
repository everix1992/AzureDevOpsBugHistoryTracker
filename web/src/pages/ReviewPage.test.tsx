import { act, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { describe, expect, it, vi } from 'vitest'
import type {
  BlindCandidateDto,
  BlindReviewDetailDto,
  CandidateDto,
  PersonDto,
  ReviewDetailDto,
  ReviewListDto,
  ReviewRequest,
  ReviewRow,
} from '../api/types'
import { DEMO_PROJECT_URL, fakeApi, type FakeCall, type FakeReply, type FakeRoute } from '../test/fakeApi'
import ReviewPage from './ReviewPage'

const DEV_A = 'dev-a@example.test'
const DEV_B = 'dev-b@example.test'

function person(key: string, displayName: string, isDeveloper = true): PersonDto {
  return { key, displayName, isDeveloper, isActive: true, isMe: key === DEV_A, seenInDevelopment: true }
}

const PEOPLE = [person(DEV_A, 'Developer A'), person(DEV_B, 'Developer B'), person('tester@example.test', 'Tester', false)]

function bug(id: number, overrides: Partial<ReviewRow> = {}): ReviewRow {
  return {
    bugId: id,
    title: `Checkout total is wrong (${id})`,
    state: 'Active',
    createdUtc: '2026-11-20T10:00:00Z',
    parentId: 900,
    parentTitle: 'Checkout',
    status: 'NeedsReview',
    reason: 'SeveralCandidates',
    method: null,
    rule: null,
    deferred: false,
    foundSprintName: 'Sprint 12',
    shares: [],
    url: `${DEMO_PROJECT_URL}/_workitems/edit/${id}`,
    ...overrides,
  }
}

function candidate(id: number, overrides: Partial<CandidateDto['fact']> = {}, names = ['Developer A']): CandidateDto {
  return {
    fact: {
      itemId: id,
      type: 'User Story',
      title: `Story ${id}`,
      state: 'Closed',
      source: 'RelatedStory',
      sameParentAsBug: false,
      createdBeforeBug: true,
      daysFromDevFinishToBug: 3,
      developerKeys: names.length === 0 ? [] : [DEV_A],
      sprintIterationId: 11,
      ...overrides,
    },
    developerNames: names,
    sprintName: 'Sprint 11',
  }
}

function detail(bugId: number, candidates: CandidateDto[], overrides: Partial<ReviewRow> = {}): ReviewDetailDto {
  return { bug: bug(bugId, overrides), candidates, decision: null }
}

function list(items: ReviewRow[]): ReviewListDto {
  return { total: items.length, items }
}

/** A blind row as a careless server might send it: the page must ignore status, rule, method and shares. */
function sampledBug(id: number): ReviewRow {
  return bug(id, {
    status: 'Attributed',
    reason: 'NoRelatedStory',
    method: 'Rule',
    rule: 'single-related-story',
    shares: [
      {
        causeItemId: 100,
        causeTitle: 'Story 100',
        developerKey: DEV_A,
        developerName: 'Developer A',
        sprintName: 'Sprint 11',
        weight: 1,
      },
    ],
  })
}

function blindCandidate(id: number): BlindCandidateDto {
  return {
    itemId: id,
    type: 'User Story',
    title: `Story ${id}`,
    state: 'Closed',
    developerKeys: [DEV_A],
    developerNames: ['Developer A'],
    sprintName: 'Sprint 11',
    daysFromDevFinishToBug: 4,
  }
}

function blindDetail(bugId: number, candidates: BlindCandidateDto[]): BlindReviewDetailDto {
  return { bug: sampledBug(bugId), candidates, decision: null }
}

function routes(extra: Record<string, FakeRoute> = {}): Record<string, FakeRoute> {
  return {
    'GET /api/people': PEOPLE,
    'GET /api/sprints': [
      { iterationId: 11, path: 'Demo\\Sprint 11', name: 'Sprint 11', start: '2026-10-19', finish: '2026-11-01' },
      { iterationId: 12, path: 'Demo\\Sprint 12', name: 'Sprint 12', start: '2026-11-02', finish: '2026-11-15' },
    ],
    'GET /api/review': list([bug(501), bug(502)]),
    'GET /api/review/501': detail(501, [candidate(100), candidate(101)]),
    'GET /api/review/502': detail(502, [candidate(110)]),
    'GET /api/review/spotcheck/stats': [],
    'POST /api/review/spotcheck': [sampledBug(601), sampledBug(602)],
    'GET /api/review/601': blindDetail(601, [blindCandidate(100), blindCandidate(101)]),
    'GET /api/review/602': blindDetail(602, [blindCandidate(120)]),
    ...extra,
  }
}

/** Answers a decision with the row as the server would: no longer needing review. */
function savedRow(call: FakeCall): FakeReply {
  const id = Number(call.path.split('/').pop())
  return { body: bug(id, { status: 'Attributed', reason: null, method: 'Review' }) }
}

function renderPage() {
  return render(<ReviewPage />)
}

const panel = () => screen.getByRole('region', { name: 'Bug' })
const queue = () => screen.getByRole('region', { name: 'Queue' })
const putBodies = (api: ReturnType<typeof fakeApi>, id: number) =>
  api.callsTo('PUT', `/api/review/${id}`).map((c) => c.body as ReviewRequest)

/**
 * Holds every PUT until `settle` is called, so a test can act while a save is in flight. `handled` resolves once
 * the page has finished with the answer: the body is read, then everything after it (the client, the panel's save
 * handler, the page's callbacks) runs as microtasks, which all drain before the macrotask that resolves `handled`.
 * Awaiting it inside `act` lets a test check what the answer did, or did not do, without guessing a delay.
 */
function holdSaves(api: ReturnType<typeof fakeApi>) {
  let release!: () => void
  const gate = new Promise<void>((resolve) => (release = resolve))
  let markHandled!: () => void
  const handled = new Promise<void>((resolve) => (markHandled = resolve))
  const inner = api.fetchMock
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
    if (init?.method !== 'PUT') return inner(input, init)
    await gate
    const response = await inner(input, init)
    const readBody = response.text.bind(response)
    response.text = async () => {
      const body = await readBody()
      setTimeout(markHandled, 0)
      return body
    }
    return response
  })
  return {
    /** Releases the held PUT and waits until the page has handled its answer. */
    settle: async () => {
      release()
      await act(() => handled)
    },
  }
}

async function turnOnSpotCheck(user: ReturnType<typeof userEvent.setup>) {
  await screen.findByRole('heading', { name: /Checkout total is wrong \(501\)/ })
  await user.click(screen.getByRole('switch', { name: 'Spot-check' }))
  await screen.findByRole('heading', { name: /Checkout total is wrong \(601\)/ })
}

describe('ReviewPage', () => {
  it('filters build the query', async () => {
    const api = fakeApi(routes())
    const user = userEvent.setup()
    renderPage()
    await screen.findByRole('heading', { name: /\(501\)/ })

    await user.selectOptions(screen.getByLabelText('Reason'), 'Several candidates')
    await user.click(screen.getByLabelText('Only where I am a candidate'))

    await waitFor(() =>
      expect(api.callsTo('GET', '/api/review').at(-1)?.url).toBe(
        '/api/review?status=NeedsReview&reason=SeveralCandidates&mine=true',
      ),
    )
    await screen.findByRole('heading', { name: /\(501\)/ })
  })

  it('candidate rows show their facts', async () => {
    fakeApi(
      routes({
        'GET /api/review/501': detail(501, [
          {
            ...candidate(100, { sameParentAsBug: true, daysFromDevFinishToBug: 9, developerKeys: [DEV_B] }),
            developerNames: ['Developer B'],
          },
        ]),
      }),
    )
    renderPage()

    const row = (await screen.findByRole('checkbox', { name: /#100/ })).closest('li')!
    expect(row).toHaveTextContent('same Feature')
    expect(row).toHaveTextContent('9 days before')
    expect(row).toHaveTextContent('Developer B')
  })

  it('siblings are collapsed by default', async () => {
    fakeApi(
      routes({
        'GET /api/review/501': detail(501, [candidate(100), candidate(200, { source: 'SiblingStory' })]),
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await screen.findByRole('checkbox', { name: /#100/ })
    expect(screen.queryByText('Story 200')).not.toBeInTheDocument()
    const toggle = screen.getByRole('button', { name: /Sibling stories/ })
    expect(toggle).toHaveAttribute('aria-expanded', 'false')

    await user.click(toggle)

    expect(screen.getByRole('checkbox', { name: /#200/ })).toBeInTheDocument()
    expect(toggle).toHaveAttribute('aria-expanded', 'true')
  })

  it('load more candidates posts for siblings', async () => {
    const api = fakeApi(
      routes({
        'POST /api/review/501/siblings': detail(501, [candidate(100), candidate(200, { source: 'SiblingStory' })]),
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole('button', { name: 'Load more candidates' }))

    expect(await screen.findByRole('checkbox', { name: /#200/ })).toBeInTheDocument()
    expect(api.callsTo('POST', '/api/review/501/siblings')).toHaveLength(1)
    expect(screen.queryByRole('button', { name: 'Load more candidates' })).not.toBeInTheDocument()
  })

  it('decisions send what was shown', async () => {
    const api = fakeApi(routes({ 'PUT /api/review/501': savedRow }))
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole('checkbox', { name: /#100/ }))
    await user.click(screen.getByRole('button', { name: 'Attribute' }))

    await waitFor(() => expect(putBodies(api, 501)).toHaveLength(1))
    expect(putBodies(api, 501)[0]).toEqual({
      outcome: 'Attribute',
      choices: [{ itemId: 100, developerKey: null }],
      shownItemIds: [100, 101],
    })
    await screen.findByRole('heading', { name: /\(502\)/ })
  })

  it('collapsed siblings are not sent as shown; looked-up items are', async () => {
    const api = fakeApi(
      routes({
        'GET /api/review/501': detail(501, [candidate(100), candidate(200, { source: 'SiblingStory' })]),
        'POST /api/review/501/lookup': candidate(4321, { source: 'Lookup' }),
        'PUT /api/review/501': savedRow,
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await user.type(await screen.findByLabelText('Work item id'), '4321')
    await user.click(screen.getByRole('button', { name: 'Look up' }))
    await screen.findByRole('checkbox', { name: /#4321/ })
    expect(screen.getByRole('button', { name: /Sibling stories/ })).toHaveAttribute('aria-expanded', 'false')
    await user.click(screen.getByRole('button', { name: 'No developer cause' }))

    await waitFor(() => expect(putBodies(api, 501)).toHaveLength(1))
    expect(putBodies(api, 501)[0]).toEqual({ outcome: 'NoDeveloperCause', shownItemIds: [100, 4321] })
    await screen.findByRole('heading', { name: /\(502\)/ })
  })

  it('siblings count as shown once their group was opened, even if closed again', async () => {
    const api = fakeApi(
      routes({
        'GET /api/review/501': detail(501, [candidate(100), candidate(200, { source: 'SiblingStory' })]),
        'PUT /api/review/501': savedRow,
      }),
    )
    const user = userEvent.setup()
    renderPage()

    const toggle = await screen.findByRole('button', { name: /Sibling stories/ })
    await user.click(toggle)
    await user.click(toggle)
    await user.click(screen.getByRole('button', { name: 'No developer cause' }))

    await waitFor(() => expect(putBodies(api, 501)).toHaveLength(1))
    expect(putBodies(api, 501)[0].shownItemIds).toEqual([100, 200])
    await screen.findByRole('heading', { name: /\(502\)/ })
  })

  it('siblings fetched with Load more count as shown', async () => {
    const api = fakeApi(
      routes({
        'POST /api/review/501/siblings': detail(501, [candidate(100), candidate(101), candidate(200, { source: 'SiblingStory' })]),
        'PUT /api/review/501': savedRow,
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole('button', { name: 'Load more candidates' }))
    await screen.findByRole('checkbox', { name: /#200/ })
    await user.click(screen.getByRole('button', { name: 'No developer cause' }))

    await waitFor(() => expect(putBodies(api, 501)).toHaveLength(1))
    expect(putBodies(api, 501)[0].shownItemIds).toEqual([100, 101, 200])
    await screen.findByRole('heading', { name: /\(502\)/ })
  })

  it('attribute is disabled with nothing selected', async () => {
    fakeApi(routes())
    const user = userEvent.setup()
    renderPage()

    const box = await screen.findByRole('checkbox', { name: /#100/ })
    expect(screen.getByRole('button', { name: 'Attribute' })).toBeDisabled()

    await user.click(box)

    expect(screen.getByRole('button', { name: 'Attribute' })).toBeEnabled()
  })

  it('candidate without developer needs one', async () => {
    const api = fakeApi(
      routes({
        'GET /api/review/501': detail(501, [candidate(100, {}, [])]),
        'PUT /api/review/501': savedRow,
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole('checkbox', { name: /#100/ }))
    const select = screen.getByRole('combobox', { name: 'Developer for #100' })
    expect(within(select).queryByRole('option', { name: 'Tester' })).not.toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Attribute' })).toBeDisabled()

    await user.selectOptions(select, 'Developer B')
    expect(screen.getByRole('button', { name: 'Attribute' })).toBeEnabled()
    await user.click(screen.getByRole('button', { name: 'Attribute' }))

    await waitFor(() => expect(putBodies(api, 501)).toHaveLength(1))
    expect(putBodies(api, 501)[0].choices).toEqual([{ itemId: 100, developerKey: DEV_B }])
    await screen.findByRole('heading', { name: /\(502\)/ })
  })

  it('a chosen candidate with a developer can be given another', async () => {
    const api = fakeApi(routes({ 'PUT /api/review/501': savedRow }))
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole('checkbox', { name: /#100/ }))
    await user.selectOptions(screen.getByRole('combobox', { name: 'Developer for #100' }), 'Developer B')
    await user.click(screen.getByRole('button', { name: 'Attribute' }))

    await waitFor(() => expect(putBodies(api, 501)).toHaveLength(1))
    expect(putBodies(api, 501)[0].choices).toEqual([{ itemId: 100, developerKey: DEV_B }])
    await screen.findByRole('heading', { name: /\(502\)/ })
  })

  it('saving advances to the next bug', async () => {
    const api = fakeApi(routes({ 'PUT /api/review/501': savedRow }))
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole('checkbox', { name: /#100/ }))
    await user.click(screen.getByRole('button', { name: 'Attribute' }))

    expect(await screen.findByRole('heading', { name: /\(502\)/ })).toBeInTheDocument()
    expect(api.callsTo('GET', '/api/review/502')).toHaveLength(1)
    expect(within(queue()).queryByText(/\(501\)/)).not.toBeInTheDocument()
  })

  it('settling the last loaded bug fetches the rest of the queue', async () => {
    let listCalls = 0
    const api = fakeApi(
      routes({
        'GET /api/review': () => {
          listCalls += 1
          return { body: listCalls === 1 ? { total: 2, items: [bug(501)] } : { total: 1, items: [bug(502)] } }
        },
        'PUT /api/review/501': savedRow,
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole('button', { name: 'No developer cause' }))

    expect(await screen.findByRole('heading', { name: /\(502\)/ })).toBeInTheDocument()
    expect(api.callsTo('GET', '/api/review')).toHaveLength(2)
    expect(screen.queryByText('Nothing to review')).not.toBeInTheDocument()
  })

  it('when only deferred or visited bugs remain, the next page of the queue is fetched', async () => {
    const api = fakeApi(
      routes({
        'GET /api/review': (call) => ({
          body: call.url.includes('skip=2') ? { total: 3, items: [bug(503)] } : { total: 3, items: [bug(501), bug(502)] },
        }),
        'GET /api/review/503': detail(503, [candidate(130)]),
        'PUT /api/review/501': () => ({ body: bug(501, { deferred: true }) }),
        'PUT /api/review/502': () => ({ body: bug(502, { deferred: true }) }),
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await screen.findByRole('checkbox', { name: /#100/ })
    await user.click(screen.getByRole('button', { name: 'Defer' }))
    await screen.findByRole('checkbox', { name: /#110/ })
    await user.click(screen.getByRole('button', { name: 'Defer' }))

    expect(await screen.findByRole('heading', { name: /\(503\)/ })).toBeInTheDocument()
    expect(api.callsTo('GET', '/api/review').at(-1)?.url).toBe('/api/review?status=NeedsReview&skip=2')
    expect(within(queue()).getByText(/\(501\)/)).toBeInTheDocument()
    expect(within(queue()).getByText(/\(503\)/)).toBeInTheDocument()
  })

  it('selecting another bug while a save is in flight keeps that selection', async () => {
    const api = fakeApi(
      routes({
        'GET /api/review': list([bug(501), bug(502), bug(503)]),
        'GET /api/review/503': detail(503, [candidate(130)]),
        'PUT /api/review/501': savedRow,
      }),
    )
    const held = holdSaves(api)
    const user = userEvent.setup()
    renderPage()

    await screen.findByRole('checkbox', { name: /#100/ })
    await user.click(screen.getByRole('button', { name: 'No developer cause' }))
    await user.click(within(queue()).getByText(/\(503\)/))
    await user.click(await screen.findByRole('checkbox', { name: /#130/ }))
    await held.settle()

    expect(within(queue()).queryByText(/\(501\)/)).not.toBeInTheDocument()
    expect(screen.getByRole('heading', { name: /\(503\)/ })).toBeInTheDocument()
    expect(screen.getByRole('checkbox', { name: /#130/ })).toBeChecked()
    expect(api.callsTo('GET', '/api/review/503')).toHaveLength(1)
    expect(api.callsTo('GET', '/api/review/502')).toHaveLength(0)
  })

  it('switching to spot-check while a save is in flight keeps normal rows out of the sample', async () => {
    const api = fakeApi(routes({ 'PUT /api/review/501': savedRow }))
    const held = holdSaves(api)
    const user = userEvent.setup()
    renderPage()

    await screen.findByRole('checkbox', { name: /#100/ })
    await user.click(screen.getByRole('button', { name: 'No developer cause' }))
    await user.click(screen.getByRole('switch', { name: 'Spot-check' }))
    await screen.findByRole('heading', { name: /\(601\)/ })
    await held.settle()
    expect(api.callsTo('PUT', '/api/review/501')).toHaveLength(1)

    expect(queue().textContent).toMatch(/\(601\)[\s\S]*\(602\)/)
    expect(queue().textContent).not.toMatch(/\(50[12]\)/)
    expect(screen.getByRole('heading', { name: /\(601\)/ })).toBeInTheDocument()
  })

  it('switching spot-check off while a save is in flight keeps sample rows out of the normal queue', async () => {
    const api = fakeApi(routes({ 'PUT /api/review/601': savedRow }))
    const held = holdSaves(api)
    const user = userEvent.setup()
    renderPage()
    await turnOnSpotCheck(user)

    await screen.findByRole('checkbox', { name: /#100/ })
    await user.click(screen.getByRole('button', { name: 'No developer cause' }))
    await user.click(screen.getByRole('switch', { name: 'Spot-check' }))
    await screen.findByRole('heading', { name: /\(501\)/ })
    await held.settle()
    expect(api.callsTo('PUT', '/api/review/601')).toHaveLength(1)

    expect(queue().textContent).toMatch(/\(501\)[\s\S]*\(502\)/)
    expect(queue().textContent).not.toMatch(/\(60[12]\)/)
    expect(screen.getByRole('heading', { name: /\(501\)/ })).toBeInTheDocument()
  })

  it('the found-sprint filter is sent', async () => {
    const api = fakeApi(routes())
    const user = userEvent.setup()
    renderPage()
    await screen.findByRole('heading', { name: /\(501\)/ })

    await user.selectOptions(screen.getByLabelText('Found in sprint'), 'Sprint 12')

    await waitFor(() =>
      expect(api.callsTo('GET', '/api/review').at(-1)?.url).toBe('/api/review?status=NeedsReview&foundSprintId=12'),
    )
    await screen.findByRole('heading', { name: /\(501\)/ })
  })

  it('defer saves and advances, keeping the bug in the queue', async () => {
    const api = fakeApi(
      routes({
        'PUT /api/review/501': () => ({ body: bug(501, { deferred: true }) }),
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await screen.findByRole('checkbox', { name: /#100/ })
    await user.click(screen.getByRole('button', { name: 'Defer' }))

    expect(await screen.findByRole('heading', { name: /\(502\)/ })).toBeInTheDocument()
    expect(putBodies(api, 501)[0]).toEqual({ outcome: 'Defer', shownItemIds: [100, 101] })
    expect(within(queue()).getByText(/\(501\)/).closest('li')).toHaveTextContent('Deferred')
  })

  it('deferring the only bug reloads it and leaves its buttons usable', async () => {
    let deferred = false
    const api = fakeApi(
      routes({
        'GET /api/review': list([bug(501)]),
        'GET /api/review/501': () => ({ body: detail(501, [candidate(100)], { deferred }) }),
        'PUT /api/review/501': () => {
          deferred = true
          return { body: bug(501, { deferred: true }) }
        },
      }),
    )
    const user = userEvent.setup()
    renderPage()

    await screen.findByRole('checkbox', { name: /#100/ })
    await user.click(screen.getByRole('button', { name: 'Defer' }))

    await waitFor(() => expect(api.callsTo('GET', '/api/review/501')).toHaveLength(2))
    await waitFor(() => expect(within(panel()).getByText('Deferred')).toBeInTheDocument())
    expect(screen.getByRole('button', { name: 'Defer' })).toBeEnabled()
  })

  it('lookup adds a selectable candidate', async () => {
    const api = fakeApi(routes({ 'POST /api/review/501/lookup': candidate(4321, { source: 'Lookup' }) }))
    const user = userEvent.setup()
    renderPage()

    await user.type(await screen.findByLabelText('Work item id'), '4321')
    await user.click(screen.getByRole('button', { name: 'Look up' }))

    const box = await screen.findByRole('checkbox', { name: /#4321/ })
    expect(api.callsTo('POST', '/api/review/501/lookup')[0].body).toEqual({ workItemId: 4321 })
    await user.click(box)
    expect(box).toBeChecked()
    expect(screen.getByRole('button', { name: 'Attribute' })).toBeEnabled()
  })

  it('empty queue shows a message', async () => {
    fakeApi(routes({ 'GET /api/review': { total: 0, items: [] } }))
    renderPage()

    expect(await screen.findByText('Nothing to review')).toBeInTheDocument()
  })

  it('spot-check is off by default', async () => {
    const api = fakeApi(routes())
    renderPage()

    await screen.findByRole('heading', { name: /\(501\)/ })
    expect(api.callsTo('GET', '/api/review')[0].url).toBe('/api/review?status=NeedsReview')
    expect(api.callsTo('POST', '/api/review/spotcheck')).toHaveLength(0)
    expect(screen.getByRole('switch', { name: 'Spot-check' })).toHaveAttribute('aria-checked', 'false')
  })

  it('spot-check requests the blind endpoints', async () => {
    const api = fakeApi(routes())
    const user = userEvent.setup()
    renderPage()

    await turnOnSpotCheck(user)

    expect(api.callsTo('POST', '/api/review/spotcheck')).toHaveLength(1)
    expect(api.callsTo('GET', '/api/review/601').map((c) => c.url)).toEqual(['/api/review/601?blind=true'])
  })

  it('spot-check has Skip and no Defer', async () => {
    const api = fakeApi(routes())
    const user = userEvent.setup()
    renderPage()
    await turnOnSpotCheck(user)
    await screen.findByRole('checkbox', { name: /#100/ })

    expect(screen.queryByRole('button', { name: 'Defer' })).not.toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Skip' }))

    expect(await screen.findByRole('heading', { name: /\(602\)/ })).toBeInTheDocument()
    expect(api.calls.filter((c) => c.method === 'PUT')).toHaveLength(0)
  })

  it('skipping the last unsettled sampled bug finishes the sample', async () => {
    const api = fakeApi(routes({ 'POST /api/review/spotcheck': [sampledBug(601)] }))
    const user = userEvent.setup()
    renderPage()
    await turnOnSpotCheck(user)

    await user.click(await screen.findByRole('button', { name: 'Skip' }))

    expect(await screen.findByText('This sample is done')).toBeInTheDocument()
    expect(screen.getByRole('button', { name: 'Draw another sample' })).toBeInTheDocument()
    expect(api.calls.filter((c) => c.method === 'PUT')).toHaveLength(0)
  })

  it('a skipped bug is not offered again after the others are settled', async () => {
    fakeApi(routes({ 'PUT /api/review/602': savedRow }))
    const user = userEvent.setup()
    renderPage()
    await turnOnSpotCheck(user)

    await user.click(await screen.findByRole('button', { name: 'Skip' }))
    await screen.findByRole('heading', { name: /\(602\)/ })
    await user.click(await screen.findByRole('button', { name: 'No developer cause' }))

    expect(await screen.findByText('This sample is done')).toBeInTheDocument()
  })

  it('spot-check stale answer is explained', async () => {
    const api = fakeApi(
      routes({
        'PUT /api/review/601': () => ({
          status: 409,
          body: { error: 'The automatic attribution has changed since the sample was drawn.' },
        }),
      }),
    )
    const user = userEvent.setup()
    renderPage()
    await turnOnSpotCheck(user)

    await user.click(await screen.findByRole('button', { name: 'No developer cause' }))

    expect(await screen.findByText(/this bug changed since it was sampled/i)).toBeInTheDocument()
    expect(await screen.findByRole('heading', { name: /\(602\)/ })).toBeInTheDocument()
    expect(putBodies(api, 601)).toHaveLength(1)
    expect(within(queue()).queryByText(/\(601\)/)).not.toBeInTheDocument()
  })

  it('spot-check shows no hints', async () => {
    fakeApi(
      routes({
        'PUT /api/review/601': (call) => ({ body: sampledBug(Number(call.path.split('/').pop())) }),
      }),
    )
    const user = userEvent.setup()
    renderPage()
    await turnOnSpotCheck(user)
    await screen.findByRole('checkbox', { name: /#100/ })

    const hints = /related|rule|attributed/i
    expect(queue().textContent).not.toMatch(hints)
    expect(panel().textContent).not.toMatch(hints)
    expect(screen.queryByLabelText('Reason')).not.toBeInTheDocument()
    expect(screen.queryByLabelText('Status')).not.toBeInTheDocument()
    expect(screen.queryByLabelText('Found in sprint')).not.toBeInTheDocument()
    expect(screen.queryByLabelText('Only where I am a candidate')).not.toBeInTheDocument()

    // Saving does not show what the server sent back either.
    await user.click(screen.getByRole('checkbox', { name: /#100/ }))
    await user.click(screen.getByRole('button', { name: 'Attribute' }))
    await screen.findByRole('heading', { name: /\(602\)/ })
    expect(queue().textContent).not.toMatch(hints)
    expect(panel().textContent).not.toMatch(hints)
  })

  it('spot-check saves with the flag', async () => {
    const api = fakeApi(routes({ 'PUT /api/review/601': savedRow }))
    const user = userEvent.setup()
    renderPage()
    await turnOnSpotCheck(user)

    await user.click(await screen.findByRole('checkbox', { name: /#100/ }))
    await user.click(screen.getByRole('button', { name: 'Attribute' }))

    await waitFor(() => expect(putBodies(api, 601)).toHaveLength(1))
    expect(putBodies(api, 601)[0]).toEqual({
      outcome: 'Attribute',
      choices: [{ itemId: 100, developerKey: null }],
      shownItemIds: [100, 101],
      spotCheck: true,
    })
    await screen.findByRole('heading', { name: /\(602\)/ })
  })

  it('spot-check shows agreement per rule', async () => {
    let stats = [{ rule: 'single-related-story', checked: 20, agreed: 18 }]
    const api = fakeApi(
      routes({
        'GET /api/review/spotcheck/stats': () => ({ body: stats }),
        'PUT /api/review/601': (call) => {
          stats = [{ rule: 'single-related-story', checked: 21, agreed: 19 }]
          return savedRow(call)
        },
      }),
    )
    const user = userEvent.setup()
    renderPage()
    await turnOnSpotCheck(user)

    const agreement = screen.getByRole('region', { name: 'Agreement' })
    expect(await within(agreement).findByText('18 of 20')).toBeInTheDocument()

    await user.click(await screen.findByRole('checkbox', { name: /#100/ }))
    await user.click(screen.getByRole('button', { name: 'Attribute' }))

    expect(await within(agreement).findByText('19 of 21')).toBeInTheDocument()
    expect(api.callsTo('GET', '/api/review/spotcheck/stats')).toHaveLength(2)
  })
})
