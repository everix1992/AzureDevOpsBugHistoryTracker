import { render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router'
import { describe, expect, it, vi } from 'vitest'
import type { ScanRun, StatusDto, TrackerSettings } from '../api/types'
import { DEMO_PROJECT_URL, fakeApi, makeSettings, makeStatus, type FakeRoute } from '../test/fakeApi'
import SetupPage from './SetupPage'

const SCOPE_TEXT = 'Create a personal access token in Azure DevOps with only the Work Items (Read) scope.'
const FAKE_PAT = 'fake-pat-value'

const STATES = [
  {
    type: 'Bug',
    states: [
      { name: 'New', historicalOnly: false },
      { name: 'Active', historicalOnly: false },
      { name: 'Closed', historicalOnly: false },
    ],
  },
  {
    type: 'User Story',
    states: [
      { name: 'New', historicalOnly: false },
      { name: 'Doing', historicalOnly: false },
    ],
  },
]

function freshRoutes(extra: Record<string, FakeRoute> = {}): Record<string, FakeRoute> {
  return {
    'GET /api/settings': { settings: makeSettings(), hasPat: false },
    'POST /api/connection/test': { ok: true, kind: 'Ok', error: null },
    'PUT /api/settings': (call) => ({
      body: { settings: (call.body as { settings: TrackerSettings }).settings, hasPat: true, backfillSuggested: false },
    }),
    'POST /api/ado/states': STATES,
    ...extra,
  }
}

function renderSetup(status: StatusDto = makeStatus(), handlers: Partial<{ onConfigured: () => void; onDone: () => void }> = {}) {
  const props = {
    refreshStatus: vi.fn(async () => {}),
    onConfigured: handlers.onConfigured ?? vi.fn(),
    onDone: handlers.onDone ?? vi.fn(),
  }
  const view = render(
    <MemoryRouter>
      <SetupPage status={status} {...props} />
    </MemoryRouter>,
  )
  const rerender = (next: StatusDto) =>
    view.rerender(
      <MemoryRouter>
        <SetupPage status={next} {...props} />
      </MemoryRouter>,
    )
  return { ...view, rerender, props }
}

async function fillConnection(user: ReturnType<typeof userEvent.setup>, url = DEMO_PROJECT_URL) {
  await user.type(await screen.findByLabelText('Project URL'), url)
  await user.type(screen.getByLabelText('Personal access token'), FAKE_PAT)
  await user.click(screen.getByRole('button', { name: 'Test connection' }))
}

async function passConnectionAndStartDate(user: ReturnType<typeof userEvent.setup>) {
  await fillConnection(user)
  await user.click(await screen.findByRole('button', { name: 'Next' }))
  await screen.findByLabelText('Tracking start date')
  await user.click(screen.getByRole('button', { name: 'Next' }))
}

describe('SetupPage', () => {
  it('names the PAT scope', async () => {
    fakeApi(freshRoutes())
    renderSetup()

    expect(await screen.findByText(SCOPE_TEXT)).toBeInTheDocument()
    expect(screen.getByLabelText('Personal access token')).toHaveAttribute('type', 'password')
  })

  it('test button reports auth failure', async () => {
    fakeApi(freshRoutes({
      'POST /api/connection/test': { ok: false, kind: 'Auth', error: 'Azure DevOps rejected the token.' },
    }))
    const user = userEvent.setup()
    renderSetup()

    await fillConnection(user)

    expect(await screen.findByRole('alert')).toHaveTextContent('PAT')
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
  })

  it('disallowed URL is explained', async () => {
    fakeApi(freshRoutes({
      'POST /api/connection/test': { ok: false, kind: 'BadUrl', error: 'That is not an allowed project URL.' },
    }))
    const user = userEvent.setup()
    renderSetup()

    await fillConnection(user, 'https://contoso-demo.example.test/Demo')

    expect(await screen.findByRole('alert')).toHaveTextContent('dev.azure.com')
    expect(screen.getByRole('button', { name: 'Next' })).toBeDisabled()
  })

  it('a team URL is explained as needing the project URL', async () => {
    fakeApi(freshRoutes({
      'POST /api/connection/test': { ok: false, kind: 'BadUrl', error: 'That is not an allowed project URL.' },
    }))
    const user = userEvent.setup()
    renderSetup()

    await fillConnection(user, `${DEMO_PROJECT_URL}/Demo%20Team`)

    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('project URL')
    expect(alert).toHaveTextContent('https://dev.azure.com/{organisation}/{project}')
  })

  it('states step lists states from the API', async () => {
    fakeApi(freshRoutes())
    const user = userEvent.setup()
    renderSetup()

    await passConnectionAndStartDate(user)

    for (const { type, states } of STATES) {
      for (const state of states) {
        const select = await screen.findByRole('combobox', { name: `${type}: ${state.name}` })
        expect(within(select).getByRole('option', { name: 'In development' })).toBeInTheDocument()
        expect(within(select).getByRole('option', { name: 'On hold' })).toHaveAttribute('value', 'OnHold')
      }
    }
    expect(screen.getAllByRole('combobox')).toHaveLength(5)
  })

  it('saves the connection with the PAT, then clears the field', async () => {
    const api = fakeApi(freshRoutes())
    const user = userEvent.setup()
    renderSetup()

    await fillConnection(user)
    await user.click(await screen.findByRole('button', { name: 'Next' }))
    await screen.findByLabelText('Tracking start date')

    const [save] = api.callsTo('PUT', '/api/settings')
    expect(save.body).toMatchObject({ settings: { projectUrl: DEMO_PROJECT_URL }, pat: FAKE_PAT })
    expect(api.calls.some((c) => c.url.includes(FAKE_PAT))).toBe(false)

    await user.click(screen.getByRole('button', { name: 'Back' }))
    expect(await screen.findByLabelText('Personal access token')).toHaveValue('')
  })

  it('ends by starting a scan and offers developers once it has finished', async () => {
    let runs: ScanRun[] = []
    const api = fakeApi(freshRoutes({
      'GET /api/scans': () => ({ body: runs }),
      'GET /api/people': [
        { key: 'dev-a@example.test', displayName: 'Developer A', isDeveloper: false, isActive: true, isMe: false, seenInDevelopment: true },
      ],
    }))
    const onConfigured = vi.fn()
    const user = userEvent.setup()
    const view = renderSetup(makeStatus(), { onConfigured })

    await completeWizard(user)

    await waitFor(() => expect(api.callsTo('PUT', '/api/settings')).toHaveLength(2))
    const final = api.callsTo('PUT', '/api/settings')[1].body as { settings: TrackerSettings; pat?: string | null }
    expect(final.pat ?? null).toBeNull()
    expect(final.settings.iterationRootPath).toBe('Demo')
    expect(final.settings.states.Bug).toEqual({ New: 'New', Active: 'New', Closed: 'New' })
    expect(onConfigured).toHaveBeenCalled()
    expect(screen.queryByRole('button', { name: 'Choose developers' })).not.toBeInTheDocument()

    view.rerender(makeStatus({ configured: true, hasPat: true, scanning: true }))
    expect(await screen.findByText(/Scanning/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Choose developers' })).not.toBeInTheDocument()

    // Still scanning: history months run straight after the first scan, so a recorded regular run is what counts.
    runs = [scanRun(1, 'Regular', 'Succeeded')]
    view.rerender(configuredStatus(runs[0], true))
    await user.click(await screen.findByRole('button', { name: 'Choose developers' }))
    expect(await screen.findByText('Developer A')).toBeInTheDocument()
  })

  it('offers developers when a history month fails after a good first scan', async () => {
    const runs = [scanRun(2, 'Backfill', 'Failed', 'History month failed.'), scanRun(1, 'Regular', 'Succeeded')]
    fakeApi(freshRoutes({ 'GET /api/scans': runs }))
    const user = userEvent.setup()
    const view = renderSetup()

    await completeWizard(user)
    view.rerender(configuredStatus(runs[0], true))

    expect(await screen.findByRole('button', { name: 'Choose developers' })).toBeInTheDocument()
    expect(screen.queryByText(/did not finish/)).not.toBeInTheDocument()
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('shows a failed first scan, then a scanning state after Scan again', async () => {
    let runs = [scanRun(1, 'Regular', 'Failed', 'Azure DevOps answered 500.')]
    const api = fakeApi(freshRoutes({
      'GET /api/scans': () => ({ body: runs }),
      'POST /api/scan': () => ({ status: 202 }),
    }))
    const user = userEvent.setup()
    const view = renderSetup()

    await completeWizard(user)
    view.rerender(configuredStatus(runs[0]))

    expect(await screen.findByRole('alert')).toHaveTextContent('The first scan did not finish: Azure DevOps answered 500.')
    expect(screen.queryByRole('button', { name: 'Choose developers' })).not.toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Scan again' }))

    expect(api.callsTo('POST', '/api/scan')).toHaveLength(1)
    expect(await screen.findByText(/Scanning Azure DevOps/)).toBeInTheDocument()
    expect(screen.queryByText(/did not finish/)).not.toBeInTheDocument()

    runs = [scanRun(2, 'Regular', 'Succeeded'), ...runs]
    view.rerender(configuredStatus(runs[0]))
    expect(await screen.findByRole('button', { name: 'Choose developers' })).toBeInTheDocument()
  })
})

function scanRun(id: number, kind: ScanRun['kind'], result: ScanRun['result'], error: string | null = null): ScanRun {
  return {
    id, kind, result, error, detail: null,
    startedUtc: '2026-12-01T10:00:00Z', finishedUtc: '2026-12-01T10:01:00Z', itemsFetched: 12, revisionsFetched: 30,
  }
}

function configuredStatus(lastScan: ScanRun, scanning = false): StatusDto {
  return makeStatus({ configured: true, hasPat: true, scanning, lastScan })
}

async function completeWizard(user: ReturnType<typeof userEvent.setup>) {
  await passConnectionAndStartDate(user)
  for (const { type, states } of STATES) {
    for (const state of states) {
      await user.selectOptions(await screen.findByRole('combobox', { name: `${type}: ${state.name}` }), 'New')
    }
  }
  await user.click(screen.getByRole('button', { name: 'Next' }))
  await user.type(await screen.findByLabelText('Iteration root'), 'Demo')
  await user.click(screen.getByRole('button', { name: 'Save and start scan' }))
  await screen.findByRole('heading', { name: 'First scan' })
}
