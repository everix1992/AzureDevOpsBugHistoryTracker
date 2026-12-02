import type { LagStats, MethodFilter, PersonDto, Sprint } from '../api/types'
import { METHOD_LABELS, followUpWindow, type MetricsFilterValues } from '../metrics'

interface Props {
  filters: MetricsFilterValues
  sprints: Sprint[]
  /** Developers from /api/people, inactive ones included. */
  developers: PersonDto[]
  developersError: string | null
  sprintsError: string | null
  lag: LagStats | null
  sprintsHidden: number
  onChange: (filters: MetricsFilterValues) => void
}

const METHODS: MethodFilter[] = ['All', 'AutomaticOnly', 'ReviewedOnly']

function lagGuidance(lag: LagStats | null): string {
  if (lag === null) return ''
  if (lag.bugs === 0 || lag.medianDays === null || lag.p80Days === null)
    return 'How long bugs take to turn up: not enough data yet.'
  return `Bugs usually turn up ${lag.medianDays} days after the work that caused them, and 80% within ${lag.p80Days} days (from ${lag.bugs} bugs).`
}

export default function MetricsFilters({
  filters,
  sprints,
  developers,
  developersError,
  sprintsError,
  lag,
  sprintsHidden,
  onChange,
}: Props) {
  const set = (change: Partial<MetricsFilterValues>) => onChange({ ...filters, ...change })
  const listed = developers.filter((d) => d.isActive || filters.includeInactive || filters.developers.includes(d.key))
  const chosen = new Set(filters.developers)
  const window = followUpWindow(filters.followUpDays)

  function toggleDeveloper(key: string, on: boolean) {
    const next = new Set(chosen)
    if (on) next.add(key)
    else next.delete(key)
    set({ developers: developers.filter((d) => next.has(d.key)).map((d) => d.key) })
  }

  const sprintOptions = sprints.map((s) => (
    <option key={s.iterationId} value={s.iterationId}>
      {s.name}
    </option>
  ))

  return (
    <div className="metrics-filters" role="group" aria-label="Filters">
      <div className="metrics-filters__row">
        <div className="metrics-filters__field">
          <label htmlFor="metrics-from">From sprint</label>
          <select
            id="metrics-from"
            value={filters.fromSprintId ?? ''}
            onChange={(e) => set({ fromSprintId: e.target.value === '' ? null : Number(e.target.value) })}
          >
            <option value="">Earliest</option>
            {sprintOptions}
          </select>
        </div>
        <div className="metrics-filters__field">
          <label htmlFor="metrics-to">To sprint</label>
          <select
            id="metrics-to"
            value={filters.toSprintId ?? ''}
            onChange={(e) => set({ toSprintId: e.target.value === '' ? null : Number(e.target.value) })}
          >
            <option value="">Latest</option>
            {sprintOptions}
          </select>
        </div>
        {sprintsError && (
          <p className="metrics-filters__error" role="alert">
            {sprintsError} Only the full range is available.
          </p>
        )}
        <fieldset className="metrics-filters__field metrics-filters__developers">
          <legend>Developers</legend>
          {developersError ? (
            <p className="metrics-filters__error" role="alert">
              {developersError} The chart still shows every developer.
            </p>
          ) : listed.length === 0 ? (
            <span className="muted">None marked yet</span>
          ) : (
            <ul className="metrics-filters__checks">
              {listed.map((d) => (
                <li key={d.key}>
                  <label className="check">
                    <input
                      type="checkbox"
                      checked={chosen.has(d.key)}
                      onChange={(e) => toggleDeveloper(d.key, e.target.checked)}
                    />
                    {d.displayName}
                    {d.isMe && <span className="muted"> (you)</span>}
                  </label>
                </li>
              ))}
            </ul>
          )}
          {!developersError && chosen.size === 0 && (
            <span className="metrics-filters__hint">None ticked shows everyone.</span>
          )}
        </fieldset>
        <label className="check metrics-filters__toggle">
          <input
            type="checkbox"
            checked={filters.includeInactive}
            onChange={(e) => set({ includeInactive: e.target.checked })}
          />
          Include inactive
        </label>
      </div>

      <div className="metrics-filters__row">
        <fieldset className="metrics-filters__field">
          <legend>Attribution</legend>
          <div className="segmented">
            {METHODS.map((m) => (
              <label key={m} className="segmented__option">
                <input
                  type="radio"
                  name="metrics-method"
                  value={m}
                  checked={filters.method === m}
                  onChange={() => set({ method: m })}
                />
                <span>{METHOD_LABELS[m]}</span>
              </label>
            ))}
          </div>
        </fieldset>
        <label className="check metrics-filters__toggle">
          <input type="checkbox" checked={filters.rolling} onChange={(e) => set({ rolling: e.target.checked })} />
          3-sprint rolling average
        </label>
        <div className="metrics-filters__field metrics-filters__window">
          <label htmlFor="metrics-window">Follow-up window</label>
          <span className="with-unit">
            <input
              id="metrics-window"
              type="number"
              min={0}
              step={1}
              placeholder="Off"
              value={filters.followUpDays}
              onChange={(e) => set({ followUpDays: e.target.value })}
            />
            days
          </span>
        </div>
        <div className="metrics-filters__lag">
          <p>{lagGuidance(lag)}</p>
          <p className="muted">
            {window === null
              ? 'Off: every bug counts, however late it turned up.'
              : `Only bugs that turned up within ${window} days of the work count.`}
          </p>
          {sprintsHidden > 0 && (
            <p className="metrics-filters__hidden">
              {sprintsHidden} recent {sprintsHidden === 1 ? 'sprint' : 'sprints'} hidden: too young for the window, so
              their bugs may not have turned up yet.
            </p>
          )}
        </div>
      </div>
    </div>
  )
}
