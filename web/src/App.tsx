import { useCallback, useEffect, useState } from 'react'
import { BrowserRouter, Navigate, Route, Routes } from 'react-router'
import { ApiError, getStatus } from './api/client'
import type { StatusDto } from './api/types'
import NavBar from './components/NavBar'
import SettingsPage from './pages/SettingsPage'
import SetupPage from './pages/SetupPage'

const FAST_POLL_MS = 2_000
const SLOW_POLL_MS = 30_000

function useStatus(fast: boolean) {
  const [status, setStatus] = useState<StatusDto | null>(null)
  const [error, setError] = useState<string | null>(null)

  const refresh = useCallback(async () => {
    try {
      setStatus(await getStatus())
      setError(null)
    } catch (e) {
      setError(e instanceof ApiError ? e.message : 'The Bug Tracker server is not answering.')
    }
  }, [])

  useEffect(() => {
    void refresh()
  }, [refresh])

  const busy = fast || !!status?.scanning || (!!status?.backfill.pending && !status.backfill.cancelled)
  useEffect(() => {
    const timer = setInterval(() => void refresh(), busy ? FAST_POLL_MS : SLOW_POLL_MS)
    return () => clearInterval(timer)
  }, [refresh, busy])

  return { status, error, refresh }
}

/** Everything inside the router; tests render it in a MemoryRouter. */
export function Shell() {
  const [finishingSetup, setFinishingSetup] = useState(false)
  const { status, error, refresh } = useStatus(finishingSetup)

  if (!status) {
    return (
      <main className="page page--center">
        {error ? (
          <div className="notice notice--bad" role="alert">
            <p>{error} It runs on this computer: start Bug Tracker, then try again.</p>
            <button type="button" className="button button--small" onClick={() => void refresh()}>
              Try again
            </button>
          </div>
        ) : (
          <p className="muted">Loading…</p>
        )}
      </main>
    )
  }

  if (!status.configured || finishingSetup) {
    return (
      <SetupPage
        status={status}
        refreshStatus={refresh}
        onConfigured={() => setFinishingSetup(true)}
        onDone={() => setFinishingSetup(false)}
      />
    )
  }

  return (
    <>
      <NavBar status={status} refreshStatus={refresh} />
      <main className="page">
        <Routes>
          <Route path="/" element={<Navigate to="/metrics" replace />} />
          <Route
            path="/metrics"
            element={<Placeholder title="Metrics" text="Bugs caused per developer per sprint will be charted here." />}
          />
          <Route
            path="/review"
            element={<Placeholder title="Review" text="Bugs waiting for a decision will be listed here." />}
          />
          <Route path="/settings" element={<SettingsPage status={status} refreshStatus={refresh} />} />
          <Route path="*" element={<Navigate to="/metrics" replace />} />
        </Routes>
      </main>
    </>
  )
}

function Placeholder({ title, text }: { title: string; text: string }) {
  return (
    <section className="placeholder">
      <h1>{title}</h1>
      <p className="muted">{text}</p>
    </section>
  )
}

export default function App() {
  return (
    <BrowserRouter>
      <Shell />
    </BrowserRouter>
  )
}
