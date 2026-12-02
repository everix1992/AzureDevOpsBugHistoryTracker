import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router'
import { describe, expect, it, vi } from 'vitest'
import type { SettingsRequest, StatusDto, TrackerSettings } from '../api/types'
import { configuredSettings, fakeApi, makeStatus, type FakeReply, type FakeRoute } from '../test/fakeApi'
import SettingsPage from './SettingsPage'

const OTHER_PROJECT_URL = 'https://dev.azure.com/contoso-demo/Other'

function saved(settings: TrackerSettings, backfillSuggested = false): FakeReply {
  return { body: { settings, hasPat: true, backfillSuggested } }
}

function routes(extra: Record<string, FakeRoute> = {}): Record<string, FakeRoute> {
  return {
    'GET /api/settings': configuredSettings(),
    'GET /api/scans': [],
    'GET /api/settings/reasons': [],
    'GET /api/people': [],
    'POST /api/ado/states': [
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
          { name: 'Active', historicalOnly: false },
          { name: 'Closed', historicalOnly: false },
        ],
      },
    ],
    ...extra,
  }
}

function renderSettings(status: StatusDto = makeStatus({ configured: true, hasPat: true })) {
  return render(
    <MemoryRouter>
      <SettingsPage status={status} refreshStatus={vi.fn(async () => {})} />
    </MemoryRouter>,
  )
}

async function changeProjectAndSave(user: ReturnType<typeof userEvent.setup>) {
  const url = await screen.findByLabelText('Project URL')
  await user.clear(url)
  await user.type(url, OTHER_PROJECT_URL)
  await user.click(screen.getByRole('button', { name: 'Save changes' }))
}

function needsResetThenSaved() {
  let calls = 0
  return (call: { body: unknown }): FakeReply => {
    calls += 1
    if (calls === 1)
      return { status: 409, body: { error: 'Changing the project URL needs the stored data to be cleared.', needsReset: true } }
    return saved((call.body as SettingsRequest).settings)
  }
}

describe('SettingsPage', () => {
  it('project change asks before resetting, and confirming re-sends with resetData', async () => {
    const api = fakeApi(routes({ 'PUT /api/settings': needsResetThenSaved() }))
    const user = userEvent.setup()
    renderSettings()

    await changeProjectAndSave(user)

    const dialog = await screen.findByRole('alertdialog')
    expect(dialog).toHaveTextContent('review decisions')
    expect(dialog).toHaveTextContent('work items')
    const first = api.callsTo('PUT', '/api/settings')[0].body as SettingsRequest
    expect(first.resetData ?? false).toBe(false)

    await user.click(screen.getByRole('button', { name: 'Clear data and switch project' }))

    await waitFor(() => expect(api.callsTo('PUT', '/api/settings')).toHaveLength(2))
    const second = api.callsTo('PUT', '/api/settings')[1].body as SettingsRequest
    expect(second.resetData).toBe(true)
    expect(second.settings.projectUrl).toBe(OTHER_PROJECT_URL)
    await waitFor(() => expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument())
  })

  it('project change: cancelling sends nothing more', async () => {
    const api = fakeApi(routes({ 'PUT /api/settings': needsResetThenSaved() }))
    const user = userEvent.setup()
    renderSettings()

    await changeProjectAndSave(user)
    await screen.findByRole('alertdialog')
    await user.click(screen.getByRole('button', { name: 'Keep the current project' }))

    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(api.callsTo('PUT', '/api/settings')).toHaveLength(1)
  })

  it('editing the project URL while the reset dialog is open closes it', async () => {
    const api = fakeApi(routes({ 'PUT /api/settings': needsResetThenSaved() }))
    const user = userEvent.setup()
    renderSettings()

    await changeProjectAndSave(user)
    await screen.findByRole('alertdialog')
    await user.type(screen.getByLabelText('Project URL'), '2')

    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument()
    expect(api.callsTo('PUT', '/api/settings')).toHaveLength(1)
    expect(screen.getByRole('button', { name: 'Save changes' })).toBeEnabled()
  })

  it('historical states are marked', async () => {
    fakeApi(routes({
      'POST /api/ado/states': [
        {
          type: 'Bug',
          states: [
            { name: 'New', historicalOnly: false },
            { name: 'Legacy Review', historicalOnly: true },
          ],
        },
        { type: 'User Story', states: [{ name: 'New', historicalOnly: false }] },
      ],
    }))
    renderSettings()

    const select = await screen.findByRole('combobox', { name: 'Bug: Legacy Review' })
    expect(select.closest('tr')).toHaveTextContent('no longer in use')
    expect(screen.getByRole('combobox', { name: 'Bug: New' }).closest('tr')).not.toHaveTextContent('no longer in use')
  })

  it('type change offers a backfill', async () => {
    const api = fakeApi(routes({
      'PUT /api/settings': (call) => saved((call.body as SettingsRequest).settings, true),
      'POST /api/backfill/start': { pending: true, nextMonth: '2026-06-01', until: '2026-12-01', cancelled: false },
    }))
    const user = userEvent.setup()
    renderSettings()

    const bugTypes = await screen.findByLabelText('Bug types')
    await user.clear(bugTypes)
    await user.type(bugTypes, 'Bug, Defect')
    await user.click(screen.getByRole('button', { name: 'Save changes' }))

    const sent = api.callsTo('PUT', '/api/settings')[0].body as SettingsRequest
    expect(sent.settings.bugTypes).toEqual(['Bug', 'Defect'])
    expect(await screen.findByText(/rescan history/i)).toBeInTheDocument()

    await user.click(screen.getByRole('button', { name: 'Rescan history' }))

    await waitFor(() => expect(api.callsTo('POST', '/api/backfill/start')).toHaveLength(1))
  })

  it('offers not-a-defect reasons found on stored bugs and keeps a saved one that is no longer found', async () => {
    const api = fakeApi(routes({
      'GET /api/settings': configuredSettings({ notADefectReasons: ['Old reason'] }),
      'GET /api/settings/reasons': ['Duplicate', 'Fixed'],
      'PUT /api/settings': (call) => saved((call.body as SettingsRequest).settings),
    }))
    const user = userEvent.setup()
    renderSettings()

    await user.click(await screen.findByRole('checkbox', { name: 'Duplicate' }))
    expect(screen.getByRole('checkbox', { name: /Old reason/ })).toBeChecked()
    await user.click(screen.getByRole('button', { name: 'Save changes' }))

    await waitFor(() => expect(api.callsTo('PUT', '/api/settings')).toHaveLength(1))
    const sent = api.callsTo('PUT', '/api/settings')[0].body as SettingsRequest
    expect([...sent.settings.notADefectReasons].sort()).toEqual(['Duplicate', 'Old reason'])
  })

  it('shows unmapped states as a warning and backfill progress with cancel', async () => {
    const api = fakeApi(routes({
      'POST /api/backfill/cancel': { pending: true, nextMonth: '2026-08-01', until: '2026-12-01', cancelled: true },
    }))
    const user = userEvent.setup()
    renderSettings(makeStatus({
      configured: true,
      hasPat: true,
      unmappedStates: [{ type: 'Bug', state: 'Triage' }],
      backfill: { pending: true, nextMonth: '2026-08-01', until: '2026-12-01', cancelled: false },
    }))

    expect(await screen.findByText(/have no category/)).toBeInTheDocument()
    await user.click(screen.getByRole('button', { name: 'Pause history scan' }))
    await waitFor(() => expect(api.callsTo('POST', '/api/backfill/cancel')).toHaveLength(1))
    expect(screen.getByRole('link', { name: /Export review log/ })).toHaveAttribute('href', '/api/review/export')
  })

  it('reports failed reasons and scan log fetches instead of showing them as empty', async () => {
    fakeApi(routes({
      'GET /api/settings/reasons': () => ({ status: 500, body: { error: 'Reasons failed.' } }),
      'GET /api/scans': () => ({ status: 500, body: { error: 'Scans failed.' } }),
    }))
    renderSettings()

    expect(await screen.findByText(/Reasons failed\./)).toBeInTheDocument()
    expect(await screen.findByText(/Scans failed\./)).toBeInTheDocument()
    expect(screen.queryByText(/No closing reasons found/)).not.toBeInTheDocument()
    expect(screen.queryByText(/No scans have run yet/)).not.toBeInTheDocument()
  })
})
