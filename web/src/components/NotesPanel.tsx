import { useState, type FormEvent } from 'react'
import { ApiError, addNote, deleteNote } from '../api/client'
import type { Note } from '../api/types'
import { formatDate, todayIso } from '../dates'

const MAX_TEXT = 200

interface Props {
  notes: Note[] | null
  loadError: string | null
  /** Note id -> its marker number on the trend. */
  numbers: Map<number, number>
  /** Applied to the latest list, so overlapping adds and deletes do not undo each other. */
  onChange: (update: (notes: Note[]) => Note[]) => void
}

const message = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)

export default function NotesPanel({ notes, loadError, numbers, onChange }: Props) {
  const [date, setDate] = useState(todayIso())
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const trimmed = text.trim()
  const sorted = [...(notes ?? [])].sort((a, b) => b.date.localeCompare(a.date) || b.id - a.id)

  async function add(e: FormEvent) {
    e.preventDefault()
    if (trimmed.length === 0 || date === '') return
    setBusy(true)
    setError(null)
    try {
      const note = await addNote({ date, text: trimmed })
      onChange((list) => [...list, note])
      setText('')
    } catch (err) {
      setError(message(err, 'The note was not saved.'))
    } finally {
      setBusy(false)
    }
  }

  async function remove(note: Note) {
    setError(null)
    try {
      await deleteNote(note.id)
      onChange((list) => list.filter((n) => n.id !== note.id))
    } catch (err) {
      setError(message(err, 'The note was not deleted.'))
    }
  }

  return (
    <div className="notes">
      <p className="hint">
        Mark when you changed how you work, so you can see whether the trend moved after it.
      </p>
      <form className="notes__form" onSubmit={add}>
        <div className="notes__field">
          <label htmlFor="note-date">Date</label>
          <input id="note-date" type="date" required value={date} onChange={(e) => setDate(e.target.value)} />
        </div>
        <div className="notes__field notes__field--text">
          <label htmlFor="note-text">Note</label>
          <input
            id="note-text"
            type="text"
            maxLength={MAX_TEXT}
            placeholder="Started a new review checklist"
            value={text}
            onChange={(e) => setText(e.target.value)}
          />
        </div>
        <button type="submit" className="button button--small" disabled={busy || trimmed.length === 0 || date === ''}>
          Add note
        </button>
      </form>
      {(error ?? loadError) && (
        <p className="notice notice--bad" role="alert">
          {error ?? loadError}
        </p>
      )}
      {notes === null ? (
        !loadError && <p className="muted">Loading notes…</p>
      ) : sorted.length === 0 ? (
        <p className="muted">No notes yet.</p>
      ) : (
        <ol className="notes__list">
          {sorted.map((n) => (
            <li key={n.id} className="notes__item">
              {numbers.has(n.id) ? (
                <span className="note-key" title="Marked on the trend">
                  {numbers.get(n.id)}
                </span>
              ) : (
                <span className="note-key note-key--off" title="Outside the sprints shown" />
              )}
              <span className="notes__date">{formatDate(n.date)}</span>
              <span className="notes__text">{n.text}</span>
              <button
                type="button"
                className="button button--quiet button--small notes__delete"
                aria-label={`Delete note from ${formatDate(n.date)}: ${n.text}`}
                onClick={() => void remove(n)}
              >
                Delete
              </button>
            </li>
          ))}
        </ol>
      )}
    </div>
  )
}
