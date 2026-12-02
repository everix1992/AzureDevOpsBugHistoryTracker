import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { describe, expect, it } from 'vitest'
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
})
