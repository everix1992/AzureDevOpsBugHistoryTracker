import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { describe, expect, it, vi } from 'vitest'
import { Shell } from './App'
import { configuredSettings, fakeApi, makeSettings, makeStatus } from './test/fakeApi'

const SCOPE_TEXT = 'Create a personal access token in Azure DevOps with only the Work Items (Read) scope.'

function renderAt(path: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <Shell />
    </MemoryRouter>,
  )
}

describe('App', () => {
  it.each(['/metrics', '/review', '/settings', '/no-such-page'])(
    'unconfigured status shows the wizard on every route (%s)',
    async (path) => {
      fakeApi({
        'GET /api/status': makeStatus({ configured: false }),
        'GET /api/settings': { settings: makeSettings(), hasPat: false },
      })

      renderAt(path)

      expect(await screen.findByText(SCOPE_TEXT)).toBeInTheDocument()
      expect(screen.queryByRole('button', { name: 'Scan now' })).not.toBeInTheDocument()
    },
  )

  it('configured status shows the page with scan status and Scan now', async () => {
    fakeApi({
      'GET /api/status': makeStatus({ configured: true, hasPat: true }),
      'GET /api/settings': configuredSettings(),
    })

    renderAt('/review')

    expect(await screen.findByRole('button', { name: 'Scan now' })).toBeEnabled()
    expect(screen.getByText('Not scanned yet')).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Review' })).toBeInTheDocument()
    expect(screen.queryByText(SCOPE_TEXT)).not.toBeInTheDocument()
  })

  it('skips a status poll while the previous status request is still answering', async () => {
    // shouldAdvanceTime keeps Testing Library's own waits working; the assertions below hold however many 2 s ticks
    // real time adds.
    vi.useFakeTimers({ shouldAdvanceTime: true })
    try {
      const api = fakeApi({
        'GET /api/status': makeStatus({ configured: true, hasPat: true, scanning: true }),
        'GET /api/settings': configuredSettings(),
      })
      const answer = api.fetchMock.getMockImplementation()!
      let held: Promise<void> | null = null
      let statusCalls = 0
      api.fetchMock.mockImplementation(async (input, init) => {
        if (String(input) === '/api/status') {
          statusCalls += 1
          if (held) await held
        }
        return answer(input, init)
      })

      renderAt('/review')
      await screen.findByRole('button', { name: 'Scan now' })

      let release!: () => void
      held = new Promise((resolve) => (release = resolve))
      const before = statusCalls
      await vi.advanceTimersByTimeAsync(2_000)
      expect(statusCalls).toBe(before + 1)
      await vi.advanceTimersByTimeAsync(6_000)
      expect(statusCalls).toBe(before + 1)

      held = null
      release()
      await vi.advanceTimersByTimeAsync(2_000)
      expect(statusCalls).toBeGreaterThan(before + 1)
    } finally {
      vi.useRealTimers()
    }
  })
})
