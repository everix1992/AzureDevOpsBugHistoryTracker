import type { StateCategory, TrackerSettings } from '../api/types'

export type StateMapping = TrackerSettings['states']

export interface StateRow {
  name: string
  /** Found only in stored history: the type no longer has this state. */
  historicalOnly: boolean
}

export interface TypeRows {
  type: string
  states: StateRow[]
}

const CATEGORIES: { value: StateCategory; label: string }[] = [
  { value: 'New', label: 'New' },
  { value: 'InDevelopment', label: 'In development' },
  { value: 'Resolved', label: 'Resolved' },
  { value: 'Closed', label: 'Closed' },
  { value: 'OnHold', label: 'On hold' },
  { value: 'Ignored', label: 'Ignored' },
]

interface Props {
  rows: TypeRows[]
  mapping: StateMapping
  onChange: (mapping: StateMapping) => void
}

const categoryOf = (mapping: StateMapping, type: string, state: string): StateCategory | undefined =>
  mapping[type]?.[state]

export default function StateMappingEditor({ rows, mapping, onChange }: Props) {
  function set(type: string, state: string, category: StateCategory | '') {
    const forType = { ...(mapping[type] ?? {}) }
    if (category === '') delete forType[state]
    else forType[state] = category
    onChange({ ...mapping, [type]: forType })
  }

  return (
    <div className="state-map">
      <dl className="legend">
        <div>
          <dt>In development</dt>
          <dd>Whoever holds an item in this state counts as its developer.</dd>
        </div>
        <div>
          <dt>Resolved</dt>
          <dd>Past development: in QA, UAT or waiting to deploy.</dd>
        </div>
        <div>
          <dt>On hold</dt>
          <dd>Paused. Counts as whatever the item was in before, so a pause during development is still development.</dd>
        </div>
        <div>
          <dt>Ignored</dt>
          <dd>Removed or otherwise not counted.</dd>
        </div>
      </dl>
      <div className="state-map__types">
        {rows.map((r) => (
          <table key={r.type} className="table state-map__table">
            <caption>{r.type}</caption>
            <thead>
              <tr>
                <th scope="col">State</th>
                <th scope="col">Category</th>
              </tr>
            </thead>
            <tbody>
              {r.states.map((s) => {
                const current = categoryOf(mapping, r.type, s.name) ?? ''
                return (
                  <tr key={s.name} className={current === '' ? 'is-unsorted' : undefined}>
                    <th scope="row">
                      {s.name}
                      {s.historicalOnly && <span className="tag">no longer in use</span>}
                    </th>
                    <td>
                      <select
                        aria-label={`${r.type}: ${s.name}`}
                        value={current}
                        onChange={(e) => set(r.type, s.name, e.target.value as StateCategory | '')}
                      >
                        <option value="">Not sorted</option>
                        {CATEGORIES.map((c) => (
                          <option key={c.value} value={c.value}>
                            {c.label}
                          </option>
                        ))}
                      </select>
                    </td>
                  </tr>
                )
              })}
            </tbody>
          </table>
        ))}
      </div>
    </div>
  )
}
