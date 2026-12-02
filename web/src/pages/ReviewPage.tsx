import { useEffect, useRef, useState } from 'react'
import { ApiError, drawSpotCheck, getPeople, getReviewList, getSpotCheckStats, getSprints } from '../api/client'
import type { PersonDto, ReviewRow, SpotCheckStatDto, Sprint } from '../api/types'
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

/** The bug after `bugId` in `rows`, or the first other bug when it was the last. */
function nextAfter(rows: ReviewRow[], bugId: number): number | null {
  const index = rows.findIndex((r) => r.bugId === bugId)
  return (rows[index + 1] ?? rows.find((r) => r.bugId !== bugId))?.bugId ?? null
}

export default function ReviewPage() {
  const [spotCheck, setSpotCheck] = useState(false)
  const [filters, setFilters] = useState<Filters>(DEFAULT_FILTERS)
  const [rows, setRows] = useState<ReviewRow[] | null>(null)
  const [total, setTotal] = useState(0)
  const [sampleSize, setSampleSize] = useState(0)
  const [selectedId, setSelectedId] = useState<number | null>(null)
  // Bumped after each save so the panel reloads even when the same bug stays selected.
  const [panelVersion, setPanelVersion] = useState(0)
  const [listError, setListError] = useState<string | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [developers, setDevelopers] = useState<PersonDto[]>([])
  const [peopleError, setPeopleError] = useState<string | null>(null)
  const [sprints, setSprints] = useState<Sprint[]>([])
  const [stats, setStats] = useState<SpotCheckStatDto[] | null>(null)
  const [statsError, setStatsError] = useState<string | null>(null)
  // Each queue load or sample draw takes a number; an answer that arrives after a newer request is dropped.
  const requestSeq = useRef(0)
  const [queueReload, setQueueReload] = useState(0)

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
    getReviewList({
      status: filters.status,
      reason: filters.reason === '' ? undefined : filters.reason,
      foundSprintId: filters.foundSprintId ?? undefined,
      mine: filters.mine ? true : undefined,
    })
      .then((list) => {
        if (seq !== requestSeq.current) return
        setListError(null)
        setRows(list.items)
        setTotal(list.total)
        setSelectedId(list.items[0]?.bugId ?? null)
      })
      .catch((e: unknown) => {
        if (seq !== requestSeq.current) return
        setRows([])
        setTotal(0)
        setSelectedId(null)
        setListError(errorText(e, 'The review list could not be read.'))
      })
  }, [spotCheck, filters, queueReload])

  async function refreshStats() {
    try {
      setStats(await getSpotCheckStats())
      setStatsError(null)
    } catch (e) {
      setStatsError(errorText(e, 'The agreement figures could not be read.'))
    }
  }

  async function drawSample() {
    const seq = ++requestSeq.current
    setRows(null)
    setSelectedId(null)
    setListError(null)
    try {
      const sample = await drawSpotCheck()
      if (seq !== requestSeq.current) return
      setRows(sample)
      setTotal(sample.length)
      setSampleSize(sample.length)
      setSelectedId(sample[0]?.bugId ?? null)
    } catch (e) {
      if (seq !== requestSeq.current) return
      setRows([])
      setSampleSize(0)
      setListError(errorText(e, 'A spot-check sample could not be drawn.'))
    }
  }

  function switchSpotCheck() {
    setNotice(null)
    if (spotCheck) {
      setRows(null)
      setSelectedId(null)
      setSpotCheck(false)
      return
    }
    setSpotCheck(true)
    setStats(null)
    void refreshStats()
    void drawSample()
  }

  function removeAndAdvance(bugId: number) {
    const current = rows ?? []
    const remaining = current.filter((r) => r.bugId !== bugId)
    // The list holds one page; once it is used up, bugs beyond it still wait on the server.
    if (!spotCheck && remaining.length === 0 && total - 1 > 0) {
      setRows(null)
      setSelectedId(null)
      setQueueReload((n) => n + 1)
      return
    }
    setRows(remaining)
    setTotal((t) => Math.max(0, t - 1))
    setSelectedId(nextAfter(current, bugId))
  }

  function onSaved(bugId: number, row: ReviewRow) {
    setPanelVersion((v) => v + 1)
    if (spotCheck) {
      setNotice(`Saved #${bugId}.`)
      removeAndAdvance(bugId)
      void refreshStats()
      return
    }
    const stillListed = row.status === filters.status && (filters.reason === '' || row.reason === filters.reason)
    setNotice(`Saved #${bugId}.`)
    if (!stillListed) {
      removeAndAdvance(bugId)
      return
    }
    const current = rows ?? []
    setRows(current.map((r) => (r.bugId === bugId ? row : r)))
    setSelectedId(nextAfter(current, bugId) ?? bugId)
  }

  function onStale(bugId: number) {
    setNotice(STALE_NOTICE)
    removeAndAdvance(bugId)
  }

  function onSkip(bugId: number) {
    setNotice(null)
    setSelectedId(nextAfter(rows ?? [], bugId) ?? bugId)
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
        <ReviewFilters
          filters={filters}
          sprints={sprints}
          onChange={(next) => {
            setNotice(null)
            setFilters(next)
          }}
        />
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
                setSelectedId(id)
              }}
              blind={spotCheck}
              empty={emptyQueue}
            />
          )}
        </section>
        <section className="bug-panel" aria-label="Bug">
          {selectedId === null ? (
            rows !== null && rows.length > 0 && <p className="muted">Choose a bug from the list.</p>
          ) : (
            <BugReviewPanel
              key={`${spotCheck ? 'blind' : 'open'}-${selectedId}-${panelVersion}`}
              bugId={selectedId}
              blind={spotCheck}
              developers={developers}
              onSaved={onSaved}
              onStale={onStale}
              onSkip={onSkip}
            />
          )}
        </section>
      </div>
    </div>
  )
}
