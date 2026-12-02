import type { CoverageRow, SprintRef } from '../api/types'

interface Props {
  rows: CoverageRow[]
  sprints: SprintRef[]
}

export default function CoverageTable({ rows, sprints }: Props) {
  const nameOf = (id: number) => sprints.find((s) => s.sprintId === id)?.name ?? `Sprint ${id}`

  return (
    <div className="scroll-table coverage">
      <table className="table">
        <caption>
          Counted by the sprint each bug was found in. The trend above counts by the sprint whose work caused the bug, so
          the two do not line up row for row.
        </caption>
        <thead>
          <tr>
            <th scope="col">Found in</th>
            <th scope="col" className="num">
              Attributed
            </th>
            <th scope="col" className="num">
              Awaiting review
            </th>
            <th scope="col" className="num">
              No developer cause
            </th>
            <th scope="col" className="num">
              Out of scope
            </th>
          </tr>
        </thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.sprintId}>
              <th scope="row">{nameOf(r.sprintId)}</th>
              <td className="num">{r.attributed}</td>
              <td className={`num${r.awaitingReview > 0 ? ' coverage__waiting' : ''}`}>{r.awaitingReview}</td>
              <td className="num">{r.noDeveloperCause}</td>
              <td className="num muted">{r.outOfScope}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}
