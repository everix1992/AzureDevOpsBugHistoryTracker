import { useEffect, useRef, useState } from 'react'
import { ApiError, drawSpotCheck, getPeople, getReviewList, getSpotCheckStats, getSprints } from '../api/client'
import type { PersonDto, ReviewListQuery, ReviewRow, SpotCheckStatDto, Sprint } from '../api/types'
import BugReviewPanel from '../components/BugReviewPanel'
import ReviewFilters from '../components/ReviewFilters'
import ReviewQueue from '../components/ReviewQueue'
import { DEFAULT_FILTERS, type Filters } from '../review'

const errorText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)

const RULE_LABELS: Record<string, string> = {
  'single-related-story': 'Only one related story',
  'single-after-same-parent': 'One related story under the same Feature',
}

const STALE_NOTICE = 'This bug changed since it was sampled, so it was left out of the check.'

function listQuery(filters: Filters): ReviewListQuery {
  return {
    status: filters.status,
    reason: filters.reason === '' ? undefined : filters.reason,
    foundSprintId: filters.foundSprintId ?? undefined,
    mine: filters.mine ? true : undefined,
  }
}

/**
 * The first bug after `bugId` in `order` (wrapping round) that passes `ok`. `order` may still hold `bugId` itself,
 * which is never picked.
 */
function pickAfter(order: ReviewRow[], bugId: number, ok: (row: ReviewRow) => boolean): number | null {
  const index = order.findIndex((r) => r.bugId === bugId)
  const rotated = index < 0 ? order : [...order.slice(index + 1), ...order.slice(0, index)]
  return rotated.find(ok)?.bugId ?? null
}

export default function ReviewPage() {
  const [spotCheck, setSpotCheck] = useState(false)
  const [filters, setFilters] = useState<Filters>(DEFAULT_FILTERS)
  const [rows, setRowsState] = useState<ReviewRow[] | null>(null)
  const [total, setTotalState] = useState(0)
  const [sampleSize, setSampleSize] = useState(0)
  const [selectedId, setSelectedState] = useState<number | null>(null)
  // Bumped when a save answers while its bug is still selected, so that panel reloads. A bug selected while the save
  // was in flight keeps its panel, and with it the owner's unsaved ticks.
  const [panelVersion, setPanelVersion] = useState(0)
  const [loadingMore, setLoadingMore] = useState(false)
  const [listError, setListError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [developers, setDevelopers] = useState<PersonDto[]>([])
  const [peopleError, setPeopleError] = useState<string | null>(null)
  const [sprints, setSprints] = useState<Sprint[]>([])
  const [stats, setStats] = useState<SpotCheckStatDto[] | null>(null)
  const [statsError, setStatsError] = useState<string | null>(null)

  // A save answers after its panel may be gone. Its callbacks read and write the queue through these refs, never
  // through values captured when the panel rendered, so overlapping saves cannot resurrect a settled bug.
  const rowsRef = useRef<ReviewRow[] | null>(null)
  const totalRef = useRef(0)
  const selectedRef = useRef<number | null>(null)
  const visited = useRef(new Set<number>())
  const skipped = useRef(new Set<number>())
  // Each queue: the normal list for one set of filters, or one spot-check sample. A callback from a panel opened in
  // an earlier queue is dropped, so a sample row can never land in the normal queue (or the reverse).
  const queueRef = useRef(0)
  const [queue, setQueue] = useState(0)
  // Each list load or sample draw takes a number; an answer that arrives after a newer request is dropped.
  const requestSeq = useRef(0)

  function setRows(next: ReviewRow[] | null) {
    rowsRef.current = next
    setRowsState(next)
  }

  function setTotal(next: number) {
    totalRef.current = next
    setTotalState(next)
  }

  function select(bugId: number | null) {
    selectedRef.current = bugId
    if (bugId !== null) visited.current.add(bugId)
    setSelectedState(bugId)
  }

  function startQueue() {
    queueRef.current += 1
    setQueue(queueRef.current)
    visited.current = new Set()
    skipped.current = new Set()
    setRows(null)
    select(null)
  }

  useEffect(() => {
    let live = true
    getPeople()
      .then((people) => {
        if (!live) return
        const devs = people.filter((p) => p.isDeveloper)
        setDevelopers(devs.sort((a, b) => Number(b.isActive) - Number(a.isActive) || a.displayName.localeCompare(b.displayName)))
      })
      .catch((e: unknown) => live && setPeopleError(errorText(e, 'The developer list could not be read.')))
    getSprints()
      .then((list) => live && setSprints(list))
      .catch(() => {})
    return () => {
      live = false
    }
  }, [])

  useEffect(() => {
    if (spotCheck) return
    const seq = ++requestSeq.current
    getReviewList(listQuery(filters))
      .then((list) => {
        if (seq !== requestSeq.current) return
        setListError(null)
        setRows(list.items)
        setTotal(list.total)
        select(list.items[0]?.bugId ?? null)
      })
      .catch((e: unknown) => {
        if (seq !== requestSeq.current) return
        setRows([])
        setTotal(0)
        select(null)
        setListError(errorText(e, 'The review list could not be read.'))
      })
  }, [spotCheck, filters])

  async function refreshStats() {
    try {
      setStats(await getSpotCheckStats())
      setStatsError(null)
    } catch (e) {
      setStatsError(errorText(e, 'The agreement figures could not be read.'))
    }
  }

  async function drawSample() {
    startQueue()
    const seq = ++requestSeq.current
    setListError(null)
    try {
      const sample = await drawSpotCheck()
      if (seq !== requestSeq.current) return
      setRows(sample)
      setTotal(sample.length)
      setSampleSize(sample.length)
      select(sample[0]?.bugId ?? null)
    } catch (e) {
      if (seq !== requestSeq.current) return
      setRows([])
      setSampleSize(0)
      setListError(errorText(e, 'A spot-check sample could not be drawn.'))
    }
  }

  /**
   * Appends the next page of the normal queue. The rows still listed are the server's first rows (it orders by
   * creation, newest first, and settled bugs have left both lists), so their count is the page offset.
   */
  async function loadMore(selectFirstNew: boolean) {
    const forQueue = queueRef.current
    setLoadingMore(true)
    try {
      const page = await getReviewList({ ...listQuery(filters), skip: rowsRef.current?.length ?? 0 })
      if (forQueue !== queueRef.current) return
      const listed = rowsRef.current ?? []
      const fresh = page.items.filter((r) => !listed.some((l) => l.bugId === r.bugId))
      setRows([...listed, ...fresh])
      setTotal(page.total)
      if (selectFirstNew && fresh.length > 0) select(fresh[0].bugId)
    } catch (e) {
      if (forQueue === queueRef.current) setListError(errorText(e, 'More bugs could not be read.'))
    } finally {
      if (forQueue === queueRef.current) setLoadingMore(false)
    }
  }

  function switchSpotCheck() {
    setNotice(null)
    setLoadingMore(false)
    if (spotCheck) {
      startQueue()
      setSpotCheck(false)
      return
    }
    setSpotCheck(true)
    setStats(null)
    void refreshStats()
    void drawSample()
  }

  function changeFilters(next: Filters) {
    setNotice(null)
    setLoadingMore(false)
    startQueue()
    setFilters(next)
  }

  /**
   * Moves on from `bugId` once it is settled, unless another bug was selected meanwhile. `order` is the queue as it
   * was, so the next bug is the one that followed `bugId` even when `bugId` has just left the list.
   */
  function advance(order: ReviewRow[], bugId: number) {
    if (selectedRef.current !== bugId) return
    const listed = rowsRef.current ?? []
    const isListed = (r: ReviewRow) => r.bugId !== bugId && listed.some((l) => l.bugId === r.bugId)

    if (spotCheck) {
      const next = pickAfter(order, bugId, (r) => isListed(r) && !skipped.current.has(r.bugId))
      if (next === null) {
        // Every bug left was skipped: the sample is done.
        setRows([])
        setTotal(0)
      }
      select(next)
      return
    }

    const unseen = (r: ReviewRow) => {
      const row = listed.find((l) => l.bugId === r.bugId)
      return !!row && isListed(r) && !row.deferred && !visited.current.has(r.bugId)
    }
    const fresh = pickAfter(order, bugId, unseen)
    if (fresh !== null) {
      select(fresh)
      return
    }
    if (listed.length < totalRef.current) {
      if (listed.length === 0) select(null)
      void loadMore(true)
      return
    }
    const next = pickAfter(order, bugId, isListed)
    select(next ?? (listed.some((r) => r.bugId === bugId) ? bugId : null))
  }

  function onSaved(forQueue: number, bugId: number, row: ReviewRow) {
    if (forQueue !== queueRef.current) return
    if (selectedRef.current === bugId) setPanelVersion((v) => v + 1)
    setNotice(`Saved #${bugId}.`)
    const before = rowsRef.current ?? []
    const stillListed =
      !spotCheck && row.status === filters.status && (filters.reason === '' || row.reason === filters.reason)
    if (stillListed) {
      setRows(before.map((r) => (r.bugId === bugId ? row : r)))
    } else {
      setRows(before.filter((r) => r.bugId !== bugId))
      setTotal(Math.max(0, totalRef.current - 1))
    }
    if (spotCheck) void refreshStats()
    advance(before, bugId)
  }

  function onStale(forQueue: number, bugId: number) {
    if (forQueue !== queueRef.current) return
    setNotice(STALE_NOTICE)
    const before = rowsRef.current ?? []
    setRows(before.filter((r) => r.bugId !== bugId))
    setTotal(Math.max(0, totalRef.current - 1))
    advance(before, bugId)
  }

  function onSkip(forQueue: number, bugId: number) {
    if (forQueue !== queueRef.current) return
    setNotice(null)
    skipped.current.add(bugId)
    advance(rowsRef.current ?? [], bugId)
  }

  const emptyQueue = spotCheck ? (
    <div className="queue__done">
      <p className="queue__empty-title">{sampleSize === 0 ? 'Nothing to spot-check' : 'This sample is done'}</p>
      <p className="hint">
        {sampleSize === 0
          ? 'No automatic attributions are waiting to be checked. New ones appear after the next scan.'
          : 'Draw another sample to keep checking.'}
      </p>
      {sampleSize > 0 && (
        <button type="button" className="button button--small" onClick={() => void drawSample()}>
          Draw another sample
        </button>
      )}
    </div>
  ) : (
    <div className="queue__done">
      <p className="queue__empty-title">Nothing to review</p>
      <p className="hint">
        {JSON.stringify(filters) === JSON.stringify(DEFAULT_FILTERS)
          ? 'Every bug in scope has been settled.'
          : 'No bug matches these filters.'}
      </p>
    </div>
  )

  return (
    <div className={`review${spotCheck ? ' review--blind' : ''}`}>
      <header className="review__header">
        <h1>Review</h1>
        <button
          type="button"
          role="switch"
          aria-checked={spotCheck}
          className="switch"
          onClick={switchSpotCheck}
        >
          <span className="switch__track" aria-hidden="true">
            <span className="switch__thumb" />
          </span>
          Spot-check
        </button>
        <p className="review__mode hint">
          {spotCheck
            ? 'A blind sample of automatic attributions. Decide each bug yourself; the automatic pick stays hidden.'
            : 'Settle the bugs the automatic rules could not attribute.'}
        </p>
        {notice && notice !== STALE_NOTICE && (
          <p className="review__saved" role="status">
            {notice}
          </p>
        )}
      </header>

      {spotCheck ? (
        <section className="agreement" aria-label="Agreement">
          <h2 className="agreement__title">Agreement with the automatic pick</h2>
          {statsError ? (
            <p className="notice notice--bad">{statsError}</p>
          ) : stats === null ? (
            <p className="muted">Loading…</p>
          ) : stats.length === 0 ? (
            <p className="muted">No spot-checks have been saved yet.</p>
          ) : (
            <dl className="agreement__list">
              {stats.map((s) => (
                <div key={s.rule} className="agreement__rule">
                  <dt title={s.rule}>{RULE_LABELS[s.rule] ?? s.rule}</dt>
                  <dd>{`${s.agreed} of ${s.checked}`}</dd>
                </div>
              ))}
            </dl>
          )}
        </section>
      ) : (
        <ReviewFilters filters={filters} sprints={sprints} onChange={changeFilters} />
      )}

      {(notice === STALE_NOTICE || listError || peopleError) && (
        <div className="review__notices">
          {listError && (
            <p className="notice notice--bad" role="alert">
              {listError}
            </p>
          )}
          {peopleError && (
            <p className="notice notice--warn" role="alert">
              {peopleError} A candidate with no developer cannot be attributed until it loads.
            </p>
          )}
          {notice === STALE_NOTICE && (
            <p className="notice notice--warn" role="status">
              {notice}
            </p>
          )}
        </div>
      )}

      <div className="review__body">
        <section className="queue" aria-label="Queue">
          {rows === null ? (
            <p className="muted queue__loading">{spotCheck ? 'Drawing a sample…' : 'Loading…'}</p>
          ) : (
            <ReviewQueue
              rows={rows}
              total={total}
              selectedId={selectedId}
              onSelect={(id) => {
                setNotice(null)
                select(id)
              }}
              blind={spotCheck}
              empty={emptyQueue}
              onLoadMore={!spotCheck && rows.length < total ? () => void loadMore(false) : null}
              loadingMore={loadingMore}
            />
          )}
        </section>
        <section className="bug-panel" aria-label="Bug">
          {selectedId === null ? (
            rows !== null && rows.length > 0 && <p className="muted">Choose a bug from the list.</p>
          ) : (
            <BugReviewPanel
              key={`${queue}-${selectedId}-${panelVersion}`}
              bugId={selectedId}
              blind={spotCheck}
              developers={developers}
              onSaved={(bugId, row) => onSaved(queue, bugId, row)}
              onStale={(bugId) => onStale(queue, bugId)}
              onSkip={(bugId) => onSkip(queue, bugId)}
            />
          )}
        </section>
      </div>
    </div>
  )
}
