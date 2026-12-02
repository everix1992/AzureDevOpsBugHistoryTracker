import type { ComparisonRow } from '../api/types'
import { colourFor, formatCount } from '../metrics'

interface Props {
  rows: ComparisonRow[]
  medianBugs: number
  /** What the median is a median of; null hides it (one developer has no median to compare with). */
  medianLabel: string | null
  colours: Map<string, string>
}

/** Rows are in name order, never by count: the table is for comparing, not ranking. */
export default function ComparisonTable({ rows: unsorted, medianBugs, medianLabel, colours }: Props) {
  const rows = [...unsorted].sort((a, b) => a.displayName.localeCompare(b.displayName))
  const showBefore = rows.some((r) => r.beforeTracking !== 0)
  const scale = Math.max(medianLabel ? medianBugs : 0, ...rows.map((r) => r.bugs), 1)
  const medianAt = `${(medianBugs / scale) * 100}%`

  return (
    <table className="table comparison">
      <thead>
        <tr>
          <th scope="col">Developer</th>
          <th scope="col" className="num">
            Bugs, at least
          </th>
          <th scope="col" className="comparison__bar-col">
            <span className="visually-hidden">
              {medianLabel ? `Bugs as a bar, with the ${medianLabel.toLowerCase()} marked` : 'Bugs as a bar'}
            </span>
          </th>
          {showBefore && (
            <th scope="col" className="num">
              Caused before tracking began
            </th>
          )}
        </tr>
      </thead>
      <tbody>
        {rows.map((r) => (
          <tr key={r.developerKey} className={r.isMe ? 'is-me' : undefined}>
            <th scope="row">
              <span className="line-key" style={{ borderColor: colourFor(colours, r.developerKey) }} />
              {r.displayName}
              {r.isMe && <span className="muted"> (you)</span>}
            </th>
            <td className="num">
              <span className="comparison__bugs">{formatCount(r.bugs)}</span>
              {r.reviewedBugs > 0 && (
                <span className="comparison__reviewed">{`${formatCount(r.reviewedBugs)} from review`}</span>
              )}
            </td>
            <td className="comparison__bar-col" aria-hidden="true">
              <span className="comparison__track">
                <span className="comparison__bar" style={{ width: `${(r.bugs / scale) * 100}%` }} />
                {medianLabel && <span className="comparison__median" style={{ left: medianAt }} />}
              </span>
            </td>
            {showBefore && <td className="num">{formatCount(r.beforeTracking)}</td>}
          </tr>
        ))}
      </tbody>
      {medianLabel && (
        <tfoot>
          <tr className="comparison__median-row">
            <th scope="row">{medianLabel}</th>
            <td className="num">{formatCount(medianBugs)}</td>
            <td className="comparison__bar-col" aria-hidden="true">
              <span className="comparison__track">
                <span className="comparison__median" style={{ left: medianAt }} />
              </span>
            </td>
            {showBefore && <td />}
          </tr>
        </tfoot>
      )}
    </table>
  )
}
