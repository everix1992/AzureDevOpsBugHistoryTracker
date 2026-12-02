import { useEffect, useState, type FormEvent } from 'react'
import {
  ApiError,
  getBlindReviewDetail,
  getReviewDetail,
  loadSiblings,
  lookupCandidate,
  saveReview,
} from '../api/client'
import type {
  BlindCandidateDto,
  CandidateDto,
  PersonDto,
  ReviewDecisionDto,
  ReviewOutcome,
  ReviewRequest,
  ReviewRow,
} from '../api/types'
import { formatDateTime } from '../dates'
import { REASON_LABELS, SOURCE_ORDER, STATUS_LABELS } from '../review'
import CandidateList, { type CandidateView, type Choices } from './CandidateList'

interface Props {
  bugId: number
  /** Spot-check mode: nothing that hints at the automatic pick is requested or shown. */
  blind: boolean
  developers: PersonDto[]
  /** Called with the server's row after a decision was saved. Never rendered in blind mode. */
  onSaved: (bugId: number, row: ReviewRow) => void
  /** Blind mode: the server refused the decision because the bug changed since it was sampled. */
  onStale: (bugId: number) => void
  onSkip: (bugId: number) => void
}

interface Loaded {
  bug: ReviewRow
  candidates: CandidateView[]
  decision: ReviewDecisionDto | null
}

const errorText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)

function fromCandidate(dto: CandidateDto): CandidateView {
  const { fact } = dto
  return {
    itemId: fact.itemId,
    type: fact.type,
    title: fact.title,
    state: fact.state,
    developerKeys: fact.developerKeys,
    developerNames: dto.developerNames,
    sprintName: dto.sprintName,
    daysFromDevFinishToBug: fact.daysFromDevFinishToBug,
    origin: { source: fact.source, sameParentAsBug: fact.sameParentAsBug, createdBeforeBug: fact.createdBeforeBug },
  }
}

function fromBlindCandidate(dto: BlindCandidateDto): CandidateView {
  return {
    itemId: dto.itemId,
    type: dto.type,
    title: dto.title,
    state: dto.state,
    developerKeys: dto.developerKeys,
    developerNames: dto.developerNames,
    sprintName: dto.sprintName,
    daysFromDevFinishToBug: dto.daysFromDevFinishToBug,
    origin: null,
  }
}

/** Grouped by source; blind candidates keep the server's order. This is also the order of `shownItemIds`. */
function displayOrder(candidates: CandidateView[]): CandidateView[] {
  const rank = (c: CandidateView) => {
    const i = SOURCE_ORDER.indexOf(c.origin?.source ?? '')
    return i < 0 ? SOURCE_ORDER.length : i
  }
  return candidates
    .map((c, i) => ({ c, i }))
    .sort((a, b) => (a.c.origin && b.c.origin ? rank(a.c) - rank(b.c) : 0) || a.i - b.i)
    .map((x) => x.c)
}

export default function BugReviewPanel({ bugId, blind, developers, onSaved, onStale, onSkip }: Props) {
  const [loaded, setLoaded] = useState<Loaded | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [choices, setChoices] = useState<Choices>(new Map())
  const [siblingsOpen, setSiblingsOpen] = useState(false)
  const [siblingsTried, setSiblingsTried] = useState(false)
  // Sibling rows count as shown only once their group has been opened during this visit (Load more opens it).
  const [siblingsSeen, setSiblingsSeen] = useState(false)
  const [loadingSiblings, setLoadingSiblings] = useState(false)
  const [siblingsMessage, setSiblingsMessage] = useState<string | null>(null)
  const [lookupId, setLookupId] = useState('')
  const [lookingUp, setLookingUp] = useState(false)
  const [lookupMessage, setLookupMessage] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [saveError, setSaveError] = useState<string | null>(null)

  useEffect(() => {
    let live = true
    const request = blind
      ? getBlindReviewDetail(bugId).then((d) => ({
          bug: d.bug,
          candidates: d.candidates.map(fromBlindCandidate),
          decision: null,
        }))
      : getReviewDetail(bugId).then((d) => ({
          bug: d.bug,
          candidates: displayOrder(d.candidates.map(fromCandidate)),
          decision: d.decision,
        }))
    request
      .then((d) => live && setLoaded(d))
      .catch((e: unknown) => live && setLoadError(errorText(e, 'This bug could not be read.')))
    return () => {
      live = false
    }
  }, [bugId, blind])

  if (loadError) return <p className="notice notice--bad" role="alert">{loadError}</p>
  if (!loaded) return <p className="muted page-loading">Loading bug #{bugId}…</p>

  const { bug, candidates, decision } = loaded
  const chosen = candidates.filter((c) => choices.has(c.itemId))
  const canAttribute =
    chosen.length > 0 && chosen.every((c) => c.developerKeys.length > 0 || choices.get(c.itemId) != null)
  const hasSiblings = candidates.some((c) => c.origin?.source === 'SiblingStory')

  function toggle(c: CandidateView) {
    setChoices((current) => {
      const next = new Map(current)
      if (next.has(c.itemId)) next.delete(c.itemId)
      else next.set(c.itemId, null)
      return next
    })
  }

  function setDeveloper(itemId: number, developerKey: string | null) {
    setChoices((current) => new Map(current).set(itemId, developerKey))
  }

  async function fetchSiblings() {
    setLoadingSiblings(true)
    setSiblingsMessage(null)
    try {
      const result = await loadSiblings(bugId)
      const fresh = result.candidates.map(fromCandidate)
      setLoaded((current) => {
        if (!current) return current
        const kept = current.candidates.filter((c) => !fresh.some((f) => f.itemId === c.itemId))
        return { ...current, candidates: displayOrder([...fresh, ...kept]) }
      })
      setSiblingsTried(true)
      setSiblingsOpen(true)
      setSiblingsSeen(true)
      if (!fresh.some((c) => c.origin?.source === 'SiblingStory'))
        setSiblingsMessage('No sibling story was finished before this bug was created.')
    } catch (e) {
      setSiblingsMessage(errorText(e, 'The sibling stories could not be read.'))
    } finally {
      setLoadingSiblings(false)
    }
  }

  async function lookup(e: FormEvent) {
    e.preventDefault()
    const id = Number(lookupId.trim())
    if (!Number.isInteger(id) || id <= 0) {
      setLookupMessage('Enter a work item id, such as 4321.')
      return
    }
    if (candidates.some((c) => c.itemId === id)) {
      setLookupMessage(`#${id} is already in the list.`)
      return
    }
    setLookingUp(true)
    setLookupMessage(null)
    try {
      const found = fromCandidate(await lookupCandidate(bugId, { workItemId: id }))
      // Blind mode drops where the item came from, as for the sampled candidates.
      const view = blind ? { ...found, origin: null } : found
      setLoaded((current) => current && { ...current, candidates: [...current.candidates, view] })
      setLookupId('')
    } catch (err) {
      setLookupMessage(errorText(err, 'The work item could not be looked up.'))
    } finally {
      setLookingUp(false)
    }
  }

  async function decide(outcome: ReviewOutcome) {
    const body: ReviewRequest = { outcome }
    if (outcome === 'Attribute')
      body.choices = chosen.map((c) => ({ itemId: c.itemId, developerKey: choices.get(c.itemId) ?? null }))
    body.shownItemIds = candidates
      .filter((c) => c.origin?.source !== 'SiblingStory' || siblingsSeen)
      .map((c) => c.itemId)
    if (blind) body.spotCheck = true
    setSaving(true)
    setSaveError(null)
    try {
      const row = await saveReview(bugId, body)
      onSaved(bugId, row)
    } catch (e) {
      setSaving(false)
      if (blind && e instanceof ApiError && e.status === 409) onStale(bugId)
      else setSaveError(errorText(e, 'The decision was not saved.'))
    }
  }

  return (
    <article className={`bug${blind ? ' bug--blind' : ''}`}>
      <header className="bug__header">
        <h2 className="bug__title">
          <span className="bug__id">#{bug.bugId}</span> {bug.title}
        </h2>
        <a className="bug__link" href={bug.url} target="_blank" rel="noreferrer">
          Open in Azure DevOps
        </a>
      </header>

      <dl className="bug__facts">
        <div>
          <dt>State</dt>
          <dd>{bug.state}</dd>
        </div>
        <div>
          <dt>Created</dt>
          <dd>{formatDateTime(bug.createdUtc)}</dd>
        </div>
        <div>
          <dt>Found in</dt>
          <dd>{bug.foundSprintName ?? 'No sprint'}</dd>
        </div>
        {bug.parentId !== null && (
          <div>
            <dt>Parent</dt>
            <dd>
              #{bug.parentId} {bug.parentTitle}
            </dd>
          </div>
        )}
        {!blind && (
          <div>
            <dt>Status</dt>
            <dd>
              {STATUS_LABELS[bug.status as keyof typeof STATUS_LABELS] ?? bug.status}
              {bug.reason && <span className="tag">{REASON_LABELS[bug.reason] ?? bug.reason}</span>}
              {bug.deferred && <span className="tag">Deferred</span>}
            </dd>
          </div>
        )}
      </dl>

      {!blind && bug.shares.length > 0 && (
        <div className="bug__current">
          <h3 className="candidate-group__title">
            Currently {bug.method === 'Rule' ? `attributed by rule ${bug.rule ?? ''}` : 'attributed by review'}
          </h3>
          <ul className="shares">
            {bug.shares.map((s) => (
              <li key={`${s.causeItemId}-${s.developerKey}`} className="share">
                #{s.causeItemId} {s.causeTitle} <span className="muted">to</span> {s.developerName}
                {s.sprintName && <span className="muted">, {s.sprintName}</span>}
                {bug.shares.length > 1 && <span className="tag">{Math.round(s.weight * 100)}%</span>}
              </li>
            ))}
          </ul>
        </div>
      )}
      {!blind && decision && (
        <p className="hint">
          Last decided {formatDateTime(decision.decidedUtc)}:{' '}
          {decision.outcome === 'Attribute'
            ? `attributed to ${decision.choices.map((c) => `#${c.itemId}`).join(', ')}`
            : decision.outcome === 'Defer'
              ? 'deferred'
              : 'no developer cause'}
          .
        </p>
      )}

      <section className="bug__candidates" aria-label="Candidates">
        <h3 className="bug__section-title">What caused this bug?</h3>
        {blind && (
          <p className="hint">
            Choose as if nothing had been picked for you. Your answer is compared with the automatic one once saved.
          </p>
        )}
        <CandidateList
          candidates={candidates}
          blind={blind}
          choices={choices}
          developers={developers}
          siblingsOpen={siblingsOpen}
          onToggleSiblings={() => {
            setSiblingsOpen((open) => !open)
            setSiblingsSeen(true)
          }}
          onLoadSiblings={blind || hasSiblings || siblingsTried ? null : () => void fetchSiblings()}
          loadingSiblings={loadingSiblings}
          siblingsMessage={siblingsMessage}
          onToggle={toggle}
          onDeveloper={setDeveloper}
        />
        <form className="lookup" onSubmit={lookup}>
          <label htmlFor="lookup-id">Work item id</label>
          <input
            id="lookup-id"
            inputMode="numeric"
            autoComplete="off"
            placeholder="4321"
            value={lookupId}
            onChange={(e) => setLookupId(e.target.value)}
          />
          <button type="submit" className="button button--small" disabled={lookingUp || lookupId.trim() === ''}>
            Look up
          </button>
          {lookupMessage && (
            <span className="lookup__message" role="status">
              {lookupMessage}
            </span>
          )}
        </form>
      </section>

      <footer className="decision-bar">
        <button
          type="button"
          className="button button--primary"
          disabled={!canAttribute || saving}
          onClick={() => void decide('Attribute')}
        >
          Attribute
        </button>
        <button type="button" className="button" disabled={saving} onClick={() => void decide('NoDeveloperCause')}>
          No developer cause
        </button>
        {blind ? (
          <button type="button" className="button button--quiet" disabled={saving} onClick={() => onSkip(bugId)}>
            Skip
          </button>
        ) : (
          <button type="button" className="button button--quiet" disabled={saving} onClick={() => void decide('Defer')}>
            Defer
          </button>
        )}
        <span className="decision-bar__note">
          {saveError ? (
            <span className="decision-bar__error" role="alert">
              {saveError}
            </span>
          ) : chosen.length > 1 ? (
            `${chosen.length} items chosen; the bug is shared between them.`
          ) : null}
        </span>
      </footer>
    </article>
  )
}
