import { useEffect, useMemo, useRef, useState } from 'react'
import { Link } from 'react-router'
import { ApiError, getMetrics, getNotes, getPeople, getSprints } from '../api/client'
import type { MetricsResult, Note, PersonDto, Sprint } from '../api/types'
import ComparisonTable from '../components/ComparisonTable'
import CoverageTable from '../components/CoverageTable'
import MetricsFilters from '../components/MetricsFilters'
import NotesPanel from '../components/NotesPanel'
import TrendChart from '../components/TrendChart'
import { todayIso } from '../dates'
import {
  DEFAULT_METRICS_FILTERS,
  formatCount,
  metricsQuery,
  placeNotes,
  seriesColours,
  type MetricsFilterValues,
  type NoteMarker,
} from '../metrics'

const errorText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)

const ROLLING_SPAN = 3

export default function MetricsPage() {
  const [filters, setFilters] = useState<MetricsFilterValues>(DEFAULT_METRICS_FILTERS)
  const [result, setResult] = useState<MetricsResult | null>(null)
  // The server takes the median over the developers asked for, so the label follows the query that was answered.
  const [resultForChosen, setResultForChosen] = useState(false)
  const [answeredKey, setAnsweredKey] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [people, setPeople] = useState<PersonDto[]>([])
  const [peopleError, setPeopleError] = useState<string | null>(null)
  const [sprints, setSprints] = useState<Sprint[]>([])
  const [sprintsError, setSprintsError] = useState<string | null>(null)
  const [notes, setNotes] = useState<Note[] | null>(null)
  const [notesError, setNotesError] = useState<string | null>(null)
  // Typing "60" asks for "6" first; an answer that arrives after a newer request is dropped.
  const requestSeq = useRef(0)

  const query = metricsQuery(filters)
  const queryKey = JSON.stringify(query)

  useEffect(() => {
    let live = true
    getPeople()
      .then((list) => live && setPeople(list))
      .catch((e: unknown) => live && setPeopleError(errorText(e, 'The developer list could not be read.')))
    getSprints()
      .then((list) => {
        const today = todayIso()
        if (live) setSprints(list.filter((s) => s.start <= today))
      })
      .catch((e: unknown) => live && setSprintsError(errorText(e, 'The sprint list could not be read.')))
    getNotes()
      .then((list) => live && setNotes(list))
      .catch((e: unknown) => live && setNotesError(errorText(e, 'The notes could not be read.')))
    return () => {
      live = false
    }
  }, [])

  useEffect(() => {
    const seq = ++requestSeq.current
    const asked = JSON.parse(queryKey) as typeof query
    getMetrics(asked)
      .then((answer) => {
        if (seq !== requestSeq.current) return
        setResult(answer)
        setResultForChosen(asked.developers !== undefined)
        setError(null)
      })
      .catch((e: unknown) => {
        if (seq === requestSeq.current) setError(errorText(e, 'The metrics could not be read.'))
      })
      .finally(() => {
        if (seq === requestSeq.current) setAnsweredKey(queryKey)
      })
  }, [queryKey])

  const loading = answeredKey !== queryKey
  const medianName = resultForChosen ? 'Median of chosen developers' : 'Team median'
  const developers = useMemo(
    () => people.filter((p) => p.isDeveloper).sort((a, b) => a.displayName.localeCompare(b.displayName)),
    [people],
  )
  const colours = useMemo(() => seriesColours(people), [people])
  const markers = useMemo(() => (result && notes ? placeNotes(notes, result.sprints) : []), [result, notes])
  const numbers = useMemo(() => new Map(markers.map((m) => [m.note.id, m.number])), [markers])

  return (
    <div className="metrics">
      <header className="metrics__header">
        <h1>Metrics</h1>
        <p className="lead">
          Bugs traced back to the sprint whose work caused them, per developer. Use it to see whether your own line is
          moving and where it sits against the team.
        </p>
      </header>

      <MetricsFilters
        filters={filters}
        sprints={sprints}
        developers={developers}
        developersError={peopleError}
        sprintsError={sprintsError}
        lag={result?.lag ?? null}
        sprintsHidden={result?.sprintsHiddenAsTooYoung ?? 0}
        onChange={setFilters}
      />

      {error && (
        <p className="notice notice--bad" role="alert">
          {error}
        </p>
      )}

      <div className={`metrics__body${loading && result ? ' is-refreshing' : ''}`} aria-busy={loading}>
        <section className="metrics__panel" aria-labelledby="trend-title">
          <div className="trend-head">
            <h2 id="trend-title">Bugs caused per sprint, at least</h2>
            {result && (
              <div className="trend-head__caveats">
                <p>
                  <strong>{result.awaitingReview}</strong>{' '}
                  {result.awaitingReview === 1 ? 'bug is' : 'bugs are'} still awaiting review and could land on these
                  sprints.{' '}
                  {result.awaitingReview > 0 && <Link to="/review">Review them</Link>}
                </p>
                {result.noSprintBugs !== 0 && (
                  <p>
                    {formatCount(result.noSprintBugs)} {result.noSprintBugs === 1 ? 'bug' : 'bugs'} came from work in no
                    sprint and {result.noSprintBugs === 1 ? 'is' : 'are'} not charted.
                  </p>
                )}
              </div>
            )}
          </div>
          {result === null ? (
            !error && <p className="muted">Loading…</p>
          ) : (
            <TrendBody
              result={result}
              rolling={filters.rolling}
              rangeSet={filters.fromSprintId !== null || filters.toSprintId !== null}
              markers={markers}
              colours={colours}
              medianLabel={result.series.length >= 2 ? medianName : null}
            />
          )}
        </section>

        <div className="metrics__pair">
          <section className="metrics__panel" aria-labelledby="comparison-title">
            <h2 id="comparison-title">Comparison</h2>
            <p className="hint">Totals over the sprints shown. Counts are minimums, like the trend.</p>
            {result === null ? null : result.comparison.length === 0 ? (
              <div className="empty">
                <p className="empty__title">No developers to compare yet</p>
                <p className="hint">
                  Mark who is a developer in <Link to="/settings">Settings</Link>.
                </p>
              </div>
            ) : (
              <ComparisonTable
                rows={result.comparison}
                medianBugs={result.medianBugs}
                medianLabel={result.comparison.length >= 2 ? medianName : null}
                colours={colours}
              />
            )}
          </section>

          <section className="metrics__panel" aria-labelledby="notes-title">
            <h2 id="notes-title">Notes</h2>
            <NotesPanel
              notes={notes}
              loadError={notesError}
              numbers={numbers}
              onChange={(update) => setNotes((list) => update(list ?? []))}
            />
          </section>
        </div>

        <section className="metrics__panel" aria-labelledby="coverage-title">
          <h2 id="coverage-title">Coverage</h2>
          {result === null ? null : result.coverage.length === 0 ? (
            <div className="empty">
              <p className="empty__title">No sprints to count yet</p>
            </div>
          ) : (
            <CoverageTable rows={result.coverage} sprints={result.sprints} />
          )}
        </section>
      </div>
    </div>
  )
}

function TrendBody({
  result,
  rolling,
  rangeSet,
  markers,
  colours,
  medianLabel,
}: {
  result: MetricsResult
  rolling: boolean
  rangeSet: boolean
  markers: NoteMarker[]
  colours: Map<string, string>
  medianLabel: string | null
}) {
  if (result.sprints.length === 0) {
    return (
      <div className="empty">
        <p className="empty__title">No sprints to show yet</p>
        <p className="hint">
          {result.sprintsHiddenAsTooYoung > 0
            ? 'Every sprint in range ended too recently for the follow-up window. Shorten the window or turn it off.'
            : rangeSet
              ? 'No sprint falls in the chosen range. Check that From comes before To, or widen the range.'
              : 'Sprints appear here once the tracking start date has passed and a scan has read the sprint dates.'}
        </p>
      </div>
    )
  }
  if (result.series.length === 0) {
    return (
      <div className="empty">
        <p className="empty__title">No developers to chart</p>
        <p className="hint">
          Mark who is a developer in <Link to="/settings">Settings</Link>, or change the developer filter.
        </p>
      </div>
    )
  }
  if (rolling && result.sprints.length < ROLLING_SPAN) {
    return (
      <div className="empty">
        <p className="empty__title">Not enough sprints for a rolling average</p>
        <p className="hint">It needs at least {ROLLING_SPAN} sprints. Widen the sprint range or turn it off.</p>
      </div>
    )
  }
  return <TrendChart result={result} rolling={rolling} markers={markers} colours={colours} medianLabel={medianLabel} />
}
