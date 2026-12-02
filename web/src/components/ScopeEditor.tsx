import { useId, useState } from 'react'
import type { TrackerSettings } from '../api/types'

export type ScopeValue = Pick<
  TrackerSettings,
  'iterationRootPath' | 'includedAreaPaths' | 'excludedAreaPaths' | 'excludedAncestorIds'
>

interface Props {
  value: ScopeValue
  onChange: (value: ScopeValue) => void
}

const lines = (text: string) =>
  text
    .split('\n')
    .map((l) => l.trim())
    .filter((l) => l.length > 0)

function parseIds(text: string): { ids: number[]; invalid: string[] } {
  const tokens = text.split(/[\s,]+/).filter((t) => t.length > 0)
  const invalid = tokens.filter((t) => !/^\d+$/.test(t) || Number(t) <= 0)
  const ids = [...new Set(tokens.filter((t) => !invalid.includes(t)).map(Number))]
  return { ids, invalid }
}

/** Keeps the raw text of each list while it is typed; a parent that reloads the value should remount it. */
export default function ScopeEditor({ value, onChange }: Props) {
  const id = useId()
  const [included, setIncluded] = useState(value.includedAreaPaths.join('\n'))
  const [excluded, setExcluded] = useState(value.excludedAreaPaths.join('\n'))
  const [ids, setIds] = useState(value.excludedAncestorIds.join('\n'))
  const invalidIds = parseIds(ids).invalid

  return (
    <div className="fields">
      <div className="field">
        <label htmlFor={`${id}-root`}>Iteration root</label>
        <input
          id={`${id}-root`}
          spellCheck={false}
          placeholder="Demo"
          value={value.iterationRootPath}
          onChange={(e) => onChange({ ...value, iterationRootPath: e.target.value })}
        />
        <p className="hint">
          Sprints are the dated iterations under this path. Leave it empty to use the project root; point it at
          your team's own tree if teams have separate sprints.
        </p>
      </div>
      <div className="field">
        <label htmlFor={`${id}-included`}>Included area paths</label>
        <textarea
          id={`${id}-included`}
          rows={3}
          spellCheck={false}
          placeholder={'Demo\\Web'}
          value={included}
          onChange={(e) => {
            setIncluded(e.target.value)
            onChange({ ...value, includedAreaPaths: lines(e.target.value) })
          }}
        />
        <p className="hint">One per line. Leave empty to include the whole project.</p>
      </div>
      <div className="field">
        <label htmlFor={`${id}-excluded`}>Excluded area paths</label>
        <textarea
          id={`${id}-excluded`}
          rows={3}
          spellCheck={false}
          value={excluded}
          onChange={(e) => {
            setExcluded(e.target.value)
            onChange({ ...value, excludedAreaPaths: lines(e.target.value) })
          }}
        />
        <p className="hint">One per line. Bugs in these areas are not counted.</p>
      </div>
      <div className="field">
        <label htmlFor={`${id}-ids`}>Excluded work items</label>
        <textarea
          id={`${id}-ids`}
          rows={2}
          spellCheck={false}
          placeholder="1234"
          value={ids}
          onChange={(e) => {
            setIds(e.target.value)
            onChange({ ...value, excludedAncestorIds: parseIds(e.target.value).ids })
          }}
        />
        <p className="hint">
          Work item ids, one per line. Bugs under these items, at any depth, are not counted: use it for a
          production-support Feature or Epic.
        </p>
        {invalidIds.length > 0 && (
          <p className="notice notice--warn">Not a work item id, so not saved: {invalidIds.join(', ')}</p>
        )}
      </div>
    </div>
  )
}
