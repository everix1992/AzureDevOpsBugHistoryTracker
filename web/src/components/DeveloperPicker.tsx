import { useEffect, useState } from 'react'
import { ApiError, getPeople, updatePerson } from '../api/client'
import type { PersonDto, PersonUpdateRequest } from '../api/types'

const message = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)

/** Each change is saved at once; the server re-runs attribution in the background after it. */
export default function DeveloperPicker() {
  const [people, setPeople] = useState<PersonDto[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [saving, setSaving] = useState<ReadonlySet<string>>(new Set())

  useEffect(() => {
    let live = true
    getPeople()
      .then((list) => live && setPeople(list))
      .catch((e: unknown) => live && setError(message(e, 'The people list could not be read.')))
    return () => {
      live = false
    }
  }, [])

  async function update(person: PersonDto, change: Partial<PersonUpdateRequest>) {
    const body: PersonUpdateRequest = {
      isDeveloper: person.isDeveloper,
      isActive: person.isActive,
      isMe: person.isMe,
      ...change,
    }
    setSaving((keys) => new Set(keys).add(person.key))
    setError(null)
    try {
      const saved = await updatePerson(person.key, body)
      // The server keeps one "me": choosing a new one clears the old.
      setPeople((list) =>
        (list ?? []).map((p) =>
          p.key === saved.key ? saved : saved.isMe && p.isMe ? { ...p, isMe: false } : p,
        ),
      )
    } catch (e) {
      setError(message(e, 'The change was not saved.'))
    } finally {
      setSaving((keys) => {
        const rest = new Set(keys)
        rest.delete(person.key)
        return rest
      })
    }
  }

  if (people === null) {
    return error ? <p className="notice notice--bad" role="alert">{error}</p> : <p className="muted">Loading people…</p>
  }
  if (people.length === 0) {
    return <p className="muted">No one has been seen yet. People appear here once a scan has read work items.</p>
  }

  return (
    <div className="developers">
      {error && (
        <p className="notice notice--bad" role="alert">
          {error}
        </p>
      )}
      <table className="table">
        <thead>
          <tr>
            <th scope="col">Person</th>
            <th scope="col">Developer</th>
            <th scope="col">Active</th>
            <th scope="col">This is me</th>
          </tr>
        </thead>
        <tbody>
          {people.map((p) => (
            <tr key={p.key} className={p.isDeveloper ? undefined : 'is-muted'}>
              <th scope="row">
                <span className="person__name">{p.displayName}</span>
                {!p.seenInDevelopment && <span className="tag">not seen in development</span>}
                <span className="person__key">{p.key}</span>
              </th>
              <td>
                <input
                  type="checkbox"
                  aria-label={`${p.displayName} is a developer`}
                  checked={p.isDeveloper}
                  disabled={saving.has(p.key)}
                  onChange={(e) => update(p, { isDeveloper: e.target.checked })}
                />
              </td>
              <td>
                <input
                  type="checkbox"
                  aria-label={`${p.displayName} is active`}
                  checked={p.isActive}
                  disabled={saving.has(p.key) || !p.isDeveloper}
                  onChange={(e) => update(p, { isActive: e.target.checked })}
                />
              </td>
              <td>
                <input
                  type="radio"
                  name="developer-me"
                  aria-label={`I am ${p.displayName}`}
                  checked={p.isMe}
                  disabled={saving.has(p.key)}
                  onChange={() => update(p, { isMe: true })}
                />
              </td>
            </tr>
          ))}
        </tbody>
      </table>
      <p className="hint">
        Inactive developers keep their place in past sprints but are hidden from comparisons by default.
      </p>
    </div>
  )
}
