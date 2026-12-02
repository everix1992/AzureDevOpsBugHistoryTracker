import { useRef, type KeyboardEvent, type ReactNode } from 'react'
import type { ReviewRow } from '../api/types'
import { REASON_LABELS } from '../review'

interface Props {
  rows: ReviewRow[]
  total: number
  selectedId: number | null
  onSelect: (bugId: number) => void
  /** Spot-check sample: only the bug's own facts are shown, never its status, reason or attribution. */
  blind: boolean
  /** Shown instead of the list when it is empty. */
  empty: ReactNode
  /** Offered below the list while the server holds more rows than are listed; null hides it. */
  onLoadMore: (() => void) | null
  loadingMore: boolean
}

export default function ReviewQueue({
  rows,
  total,
  selectedId,
  onSelect,
  blind,
  empty,
  onLoadMore,
  loadingMore,
}: Props) {
  const listRef = useRef<HTMLUListElement>(null)

  function onKeyDown(e: KeyboardEvent<HTMLUListElement>) {
    if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return
    e.preventDefault()
    const index = rows.findIndex((r) => r.bugId === selectedId)
    const next = rows[Math.min(rows.length - 1, Math.max(0, index + (e.key === 'ArrowDown' ? 1 : -1)))]
    if (!next) return
    onSelect(next.bugId)
    listRef.current?.querySelector<HTMLButtonElement>(`[data-bug-id="${next.bugId}"]`)?.focus()
  }

  if (rows.length === 0) return <div className="queue__empty">{empty}</div>

  return (
    <>
      <p className="queue__count">
        {blind
          ? `${rows.length} ${rows.length === 1 ? 'bug' : 'bugs'} left in this sample`
          : rows.length < total
            ? `Showing ${rows.length} of ${total} bugs`
            : `${total} ${total === 1 ? 'bug' : 'bugs'}`}
      </p>
      <ul className="queue__list" ref={listRef} onKeyDown={onKeyDown}>
        {rows.map((r) => (
          <li key={r.bugId} className={`queue__item${r.bugId === selectedId ? ' is-selected' : ''}`}>
            <button
              type="button"
              data-bug-id={r.bugId}
              aria-current={r.bugId === selectedId ? 'true' : undefined}
              onClick={() => onSelect(r.bugId)}
            >
              <span className="queue__title">
                <span className="queue__id">#{r.bugId}</span> {r.title}
              </span>
              <span className="queue__meta">
                <span>{r.foundSprintName ?? 'No sprint'}</span>
                {!blind && r.reason && <span>{REASON_LABELS[r.reason] ?? r.reason}</span>}
                {!blind && r.deferred && <span className="tag">Deferred</span>}
              </span>
            </button>
          </li>
        ))}
      </ul>
      {onLoadMore && (
        <div className="queue__more">
          <button type="button" className="button button--small" onClick={onLoadMore} disabled={loadingMore}>
            {loadingMore ? 'Loading…' : 'Load more bugs'}
          </button>
        </div>
      )}
    </>
  )
}
