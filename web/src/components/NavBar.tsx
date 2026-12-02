import { useState } from 'react'
import { NavLink } from 'react-router'
import { ApiError, startScan } from '../api/client'
import type { StatusDto } from '../api/types'
import ScanStatus from './ScanStatus'

interface Props {
  status: StatusDto
  refreshStatus: () => Promise<void>
}

const LINKS = [
  { to: '/metrics', label: 'Metrics' },
  { to: '/review', label: 'Review' },
  { to: '/settings', label: 'Settings' },
]

export default function NavBar({ status, refreshStatus }: Props) {
  const [requesting, setRequesting] = useState(false)
  const [message, setMessage] = useState<string | null>(null)

  async function scanNow() {
    setRequesting(true)
    setMessage(null)
    try {
      await startScan()
    } catch (e) {
      setMessage(e instanceof ApiError && e.status === 409 ? e.message : 'The scan could not be started.')
    } finally {
      setRequesting(false)
      await refreshStatus()
    }
  }

  return (
    <header className={`navbar${status.scanning ? ' navbar--scanning' : ''}`}>
      <span className="navbar__brand">Bug Tracker</span>
      <nav aria-label="Pages">
        <ul className="navbar__links">
          {LINKS.map((link) => (
            <li key={link.to}>
              <NavLink to={link.to} className="navbar__link">
                {link.label}
              </NavLink>
            </li>
          ))}
        </ul>
      </nav>
      <div className="navbar__scan">
        {status.demo && <span className="tag tag--demo">Demo data</span>}
        <ScanStatus status={status} />
        {message && (
          <span className="navbar__message" role="alert">
            {message}
          </span>
        )}
        <button
          type="button"
          className="button button--small"
          onClick={scanNow}
          disabled={requesting || status.scanning}
        >
          Scan now
        </button>
      </div>
    </header>
  )
}
