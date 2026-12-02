import type { StatusDto } from '../api/types'
import { formatAgo, formatDateTime, formatMonth } from '../dates'

type Tone = 'busy' | 'ok' | 'bad' | 'idle'

function describe(status: StatusDto): { tone: Tone; text: string; title?: string } {
  const last = status.lastScan
  if (status.scanning) return { tone: 'busy', text: 'Scanning' }
  if (!last) return { tone: 'idle', text: 'Not scanned yet' }
  const when = last.finishedUtc ?? last.startedUtc
  const title = `${formatDateTime(when)}${last.error ? `: ${last.error}` : ''}`
  switch (last.result) {
    case 'Succeeded':
      return { tone: 'ok', text: `Scanned ${formatAgo(when)}`, title }
    case 'AuthFailed':
      return { tone: 'bad', text: 'Azure DevOps rejected the PAT', title }
    case 'Cancelled':
      return { tone: 'idle', text: `Scan stopped ${formatAgo(when)}`, title }
    default:
      return { tone: 'bad', text: `Scan failed ${formatAgo(when)}`, title }
  }
}

/** One line: the latest scan, and the history scan's position while one is pending. */
export default function ScanStatus({ status }: { status: StatusDto }) {
  const { tone, text, title } = describe(status)
  const { backfill } = status
  return (
    <span className="scan-status" aria-live="polite">
      <span className={`scan-dot scan-dot--${tone}`} aria-hidden="true" />
      <span title={title}>{text}</span>
      {backfill.pending && backfill.nextMonth && (
        <span className="scan-status__history">
          {backfill.cancelled ? 'History paused' : `History at ${formatMonth(backfill.nextMonth)}`}
        </span>
      )}
    </span>
  )
}
