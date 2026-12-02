import type { PersonDto } from '../api/types'
import { SOURCE_ORDER } from '../review'

/** Where a candidate came from; absent in spot-check mode, where it would hint at the automatic pick. */
export interface CandidateSource {
  source: string
  sameParentAsBug: boolean
  createdBeforeBug: boolean
}

export interface CandidateView {
  itemId: number
  type: string
  title: string
  state: string
  developerKeys: string[]
  developerNames: string[]
  sprintName: string | null
  daysFromDevFinishToBug: number | null
  origin: CandidateSource | null
}

const LABELS: Record<string, string> = {
  RelatedStory: 'Related stories',
  RelatedBug: 'Related bugs',
  SiblingStory: 'Sibling stories',
  Lookup: 'Looked up',
}

const SIBLINGS = 'SiblingStory'

function lagText(days: number | null): string {
  if (days === null) return 'development not finished'
  if (days === 0) return 'finished the same day as the bug'
  const n = Math.abs(days)
  return `finished ${n} ${n === 1 ? 'day' : 'days'} ${days > 0 ? 'before' : 'after'} the bug`
}

/** Chosen item id -> developer key, or null to keep the developers found on the item. */
export type Choices = Map<number, string | null>

interface Props {
  /** Already in display order: grouped by source in SOURCE_ORDER, or the server's order when blind. */
  candidates: CandidateView[]
  blind: boolean
  choices: Choices
  developers: PersonDto[]
  siblingsOpen: boolean
  onToggleSiblings: () => void
  /** Offered when no sibling stories are listed; null hides the button. */
  onLoadSiblings: (() => void) | null
  loadingSiblings: boolean
  siblingsMessage: string | null
  onToggle: (candidate: CandidateView) => void
  onDeveloper: (itemId: number, developerKey: string | null) => void
}

export default function CandidateList(props: Props) {
  const { candidates, blind } = props

  if (blind) {
    return candidates.length === 0 ? (
      <p className="muted">No candidates. Look up a work item below.</p>
    ) : (
      <ul className="candidates">
        {candidates.map((c) => (
          <CandidateRow key={c.itemId} candidate={c} {...props} />
        ))}
      </ul>
    )
  }

  const groups = SOURCE_ORDER.map((source) => ({
    source,
    label: LABELS[source],
    items: candidates.filter((c) => c.origin?.source === source),
  }))
  const other = candidates.filter((c) => !SOURCE_ORDER.includes(c.origin?.source ?? ''))
  if (other.length > 0) groups.push({ source: 'Other', label: 'Other', items: other })

  return (
    <div className="candidate-groups">
      {groups.map((g) =>
        g.source === SIBLINGS ? (
          <SiblingGroup key={g.source} items={g.items} {...props} />
        ) : (
          g.items.length > 0 && (
            <section key={g.source} className="candidate-group" aria-label={g.label}>
              <h3 className="candidate-group__title">
                {g.label} <span className="candidate-group__count">{g.items.length}</span>
              </h3>
              <ul className="candidates">
                {g.items.map((c) => (
                  <CandidateRow key={c.itemId} candidate={c} {...props} />
                ))}
              </ul>
            </section>
          )
        ),
      )}
      {candidates.length === 0 && <p className="muted">No related or sibling items are stored for this bug.</p>}
    </div>
  )
}

function SiblingGroup(props: Props & { items: CandidateView[] }) {
  const { items, siblingsOpen, onToggleSiblings, onLoadSiblings, loadingSiblings, siblingsMessage } = props
  if (items.length === 0) {
    if (!onLoadSiblings && !siblingsMessage) return null
    return (
      <section className="candidate-group" aria-label="Sibling stories">
        <div className="candidate-group__more">
          {onLoadSiblings && (
            <button type="button" className="button button--small" onClick={onLoadSiblings} disabled={loadingSiblings}>
              Load more candidates
            </button>
          )}
          <span className="hint">
            {siblingsMessage ??
              (loadingSiblings
                ? 'Reading the other stories under the same parent…'
                : 'Reads the other stories under the same parent from Azure DevOps.')}
          </span>
        </div>
      </section>
    )
  }
  return (
    <section className="candidate-group" aria-label="Sibling stories">
      <button
        type="button"
        className="candidate-group__toggle"
        aria-expanded={siblingsOpen}
        onClick={onToggleSiblings}
      >
        <span className="candidate-group__chevron" aria-hidden="true" />
        Sibling stories <span className="candidate-group__count">{items.length}</span>
      </button>
      {siblingsOpen && (
        <ul className="candidates">
          {items.map((c) => (
            <CandidateRow key={c.itemId} candidate={c} {...props} />
          ))}
        </ul>
      )}
    </section>
  )
}

function CandidateRow({
  candidate: c,
  choices,
  developers,
  onToggle,
  onDeveloper,
}: Props & { candidate: CandidateView }) {
  const chosen = choices.has(c.itemId)
  const pick = choices.get(c.itemId) ?? ''
  const needsDeveloper = c.developerKeys.length === 0
  const label = `#${c.itemId} ${c.title}`
  return (
    <li className={`candidate${chosen ? ' is-chosen' : ''}`}>
      <input
        type="checkbox"
        id={`candidate-${c.itemId}`}
        checked={chosen}
        onChange={() => onToggle(c)}
        aria-label={`Choose ${label}`}
      />
      <label className="candidate__main" htmlFor={`candidate-${c.itemId}`}>
        <span className="candidate__title">
          <span className="candidate__id">#{c.itemId}</span> {c.title}
        </span>
        <span className="candidate__facts">
          <span>{c.type}</span>
          <span>{c.state}</span>
          {c.origin?.sameParentAsBug && <span className="fact fact--strong">same Feature</span>}
          <span>{lagText(c.daysFromDevFinishToBug)}</span>
          {c.origin && !c.origin.createdBeforeBug && <span className="fact">created after the bug</span>}
        </span>
      </label>
      <span className="candidate__who">
        <span className={needsDeveloper ? 'muted' : undefined}>
          {needsDeveloper ? 'No developer found' : c.developerNames.join(', ')}
        </span>
        <span className="candidate__sprint">{c.sprintName ?? 'No sprint'}</span>
      </span>
      {chosen && (
        <div className={`candidate__pick${needsDeveloper && pick === '' ? ' is-missing' : ''}`}>
          <label htmlFor={`developer-${c.itemId}`}>Developer</label>
          <select
            id={`developer-${c.itemId}`}
            aria-label={`Developer for #${c.itemId}`}
            value={pick}
            onChange={(e) => onDeveloper(c.itemId, e.target.value === '' ? null : e.target.value)}
          >
            <option value="">
              {needsDeveloper ? 'Choose a developer' : `${c.developerNames.join(', ')} (as found)`}
            </option>
            {developers.map((d) => (
              <option key={d.key} value={d.key}>
                {d.displayName}
              </option>
            ))}
          </select>
        </div>
      )}
    </li>
  )
}
