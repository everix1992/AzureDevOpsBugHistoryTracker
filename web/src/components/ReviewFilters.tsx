import type { AttributionStatus, Sprint } from '../api/types'
import { REASON_LABELS, STATUS_LABELS, type Filters } from '../review'

const REASONS_BY_STATUS: Partial<Record<AttributionStatus, string[]>> = {
  NeedsReview: ['NoRelatedStory', 'SeveralCandidates', 'NoDeveloperFound', 'ReviewOutdated'],
  OutOfScope: ['BeforeStartDate', 'IgnoredState', 'AreaFilter', 'ExcludedAncestor', 'NotADefect', 'Gone'],
}

interface Props {
  filters: Filters
  sprints: Sprint[]
  onChange: (filters: Filters) => void
}

export default function ReviewFilters({ filters, sprints, onChange }: Props) {
  const reasons = REASONS_BY_STATUS[filters.status] ?? []
  const newestFirst = [...sprints].sort((a, b) => b.start.localeCompare(a.start))

  return (
    <div className="review-filters" role="group" aria-label="Filters">
      <div className="review-filters__field">
        <label htmlFor="filter-status">Status</label>
        <select
          id="filter-status"
          value={filters.status}
          onChange={(e) => onChange({ ...filters, status: e.target.value as AttributionStatus, reason: '' })}
        >
          {Object.entries(STATUS_LABELS).map(([value, label]) => (
            <option key={value} value={value}>
              {label}
            </option>
          ))}
        </select>
      </div>
      {reasons.length > 0 && (
        <div className="review-filters__field">
          <label htmlFor="filter-reason">Reason</label>
          <select
            id="filter-reason"
            value={filters.reason}
            onChange={(e) => onChange({ ...filters, reason: e.target.value as Filters['reason'] })}
          >
            <option value="">Any reason</option>
            {reasons.map((r) => (
              <option key={r} value={r}>
                {REASON_LABELS[r]}
              </option>
            ))}
          </select>
        </div>
      )}
      <div className="review-filters__field">
        <label htmlFor="filter-sprint">Found in sprint</label>
        <select
          id="filter-sprint"
          value={filters.foundSprintId ?? ''}
          onChange={(e) => onChange({ ...filters, foundSprintId: e.target.value === '' ? null : Number(e.target.value) })}
        >
          <option value="">Any sprint</option>
          {newestFirst.map((s) => (
            <option key={s.iterationId} value={s.iterationId}>
              {s.name}
            </option>
          ))}
        </select>
      </div>
      <label className="check review-filters__mine">
        <input
          type="checkbox"
          checked={filters.mine}
          onChange={(e) => onChange({ ...filters, mine: e.target.checked })}
        />
        Only where I am a candidate
      </label>
    </div>
  )
}
