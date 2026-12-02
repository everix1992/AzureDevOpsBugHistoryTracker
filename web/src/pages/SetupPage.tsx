import { useEffect, useState, type ReactNode } from 'react'
import { useNavigate } from 'react-router'
import { ApiError, getAdoStates, getScans, getSettings, saveSettings, startScan } from '../api/client'
import type { ScanRun, StatusDto, TrackerSettings, TypeStatesDto } from '../api/types'
import ConnectionForm, { type ConnectionValue } from '../components/ConnectionForm'
import DeveloperPicker from '../components/DeveloperPicker'
import ScopeEditor, { type ScopeValue } from '../components/ScopeEditor'
import StateMappingEditor, { type StateMapping, type TypeRows } from '../components/StateMappingEditor'
import { formatDate, isSetDate, todayIso } from '../dates'

type Step = 'connection' | 'start' | 'states' | 'scope' | 'scan' | 'developers'

const STEPS: { id: Step; label: string }[] = [
  { id: 'connection', label: 'Connection' },
  { id: 'start', label: 'Tracking start date' },
  { id: 'states', label: 'States' },
  { id: 'scope', label: 'Scope' },
  { id: 'scan', label: 'First scan' },
  { id: 'developers', label: 'Developers' },
]

interface Props {
  status: StatusDto
  refreshStatus: () => Promise<void>
  /** Called just before the save that completes the configuration, so the wizard stays up for the scan. */
  onConfigured: () => void
  onDone: () => void
}

function countUnsorted(rows: TypeRows[], mapping: StateMapping): number {
  return rows.flatMap((r) => r.states.filter((s) => !s.historicalOnly && mapping[r.type]?.[s.name] === undefined))
    .length
}

const errorText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)

const splitList = (text: string) =>
  text
    .split(',')
    .map((t) => t.trim())
    .filter((t) => t.length > 0)

export default function SetupPage({ status, refreshStatus, onConfigured, onDone }: Props) {
  const navigate = useNavigate()
  const today = todayIso()
  const [step, setStep] = useState<Step>('connection')
  const [base, setBase] = useState<TrackerSettings | null>(null)
  const [hasPat, setHasPat] = useState(false)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [connection, setConnection] = useState<ConnectionValue>({ projectUrl: '', pat: '' })
  const [connectionOk, setConnectionOk] = useState(false)
  const [startDate, setStartDate] = useState(today)
  const [bugTypes, setBugTypes] = useState('')
  const [storyTypes, setStoryTypes] = useState('')
  const [adoStates, setAdoStates] = useState<TypeStatesDto[] | null>(null)
  const [statesError, setStatesError] = useState<string | null>(null)
  const [mapping, setMapping] = useState<StateMapping>({})
  const [scope, setScope] = useState<ScopeValue>({
    iterationRootPath: '',
    includedAreaPaths: [],
    excludedAreaPaths: [],
    excludedAncestorIds: [],
  })
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [runs, setRuns] = useState<ScanRun[] | null>(null)
  const [runsError, setRunsError] = useState<string | null>(null)
  const [runsRequest, setRunsRequest] = useState(0)
  /** The newest regular run when "Scan again" was pressed; its failure is stale until a newer one is recorded. */
  const [retryAfterRunId, setRetryAfterRunId] = useState<number | null>(null)

  useEffect(() => {
    let live = true
    getSettings()
      .then(({ settings, hasPat }) => {
        if (!live) return
        setBase(settings)
        setHasPat(hasPat)
        setConnection({ projectUrl: settings.projectUrl, pat: '' })
        if (isSetDate(settings.trackingStartDate) && settings.trackingStartDate <= todayIso())
          setStartDate(settings.trackingStartDate)
        setBugTypes(settings.bugTypes.join(', '))
        setStoryTypes(settings.storyTypes.join(', '))
        setMapping(settings.states)
        setScope({
          iterationRootPath: settings.iterationRootPath,
          includedAreaPaths: settings.includedAreaPaths,
          excludedAreaPaths: settings.excludedAreaPaths,
          excludedAncestorIds: settings.excludedAncestorIds,
        })
      })
      .catch((e: unknown) => live && setLoadError(errorText(e, 'The settings could not be read.')))
    return () => {
      live = false
    }
  }, [])

  // Status carries only the latest run of any kind, and history months run straight after the regular scan, so the
  // first scan is judged from the run list.
  const lastScanId = status.lastScan?.id
  useEffect(() => {
    if (step !== 'scan' || lastScanId === undefined) return
    let live = true
    getScans()
      .then((list) => {
        if (!live) return
        setRuns(list)
        setRunsError(null)
      })
      .catch((e: unknown) => live && setRunsError(errorText(e, 'The scan log could not be read.')))
    return () => {
      live = false
    }
  }, [step, lastScanId, runsRequest])

  function go(next: Step) {
    setError(null)
    setStep(next)
  }

  async function save(settings: TrackerSettings, pat?: string) {
    const saved = await saveSettings(pat ? { settings, pat } : { settings })
    setBase(saved.settings)
    setHasPat(saved.hasPat)
    return saved
  }

  async function run(action: () => Promise<void>, fallback: string) {
    setBusy(true)
    setError(null)
    try {
      await action()
    } catch (e) {
      setError(errorText(e, fallback))
    } finally {
      setBusy(false)
    }
  }

  const saveConnection = () =>
    run(async () => {
      if (!base) return
      await save(
        { ...base, projectUrl: connection.projectUrl.trim(), trackingStartDate: startDate },
        connection.pat.trim() || undefined,
      )
      setConnection((c) => ({ ...c, pat: '' }))
      go('start')
    }, 'The connection could not be saved.')

  async function loadStates() {
    setStatesError(null)
    setAdoStates(null)
    try {
      setAdoStates(await getAdoStates())
    } catch (e) {
      setStatesError(errorText(e, 'The states could not be read from Azure DevOps.'))
    }
  }

  function enterStates() {
    go('states')
    if (adoStates === null) void loadStates()
  }

  const saveTypesAndReload = () =>
    run(async () => {
      if (!base) return
      await save({ ...base, bugTypes: splitList(bugTypes), storyTypes: splitList(storyTypes) })
      await loadStates()
    }, 'The work item types could not be saved.')

  const finish = () =>
    run(async () => {
      if (!base) return
      onConfigured()
      // This save completes the configuration, so the server requests the first scan itself.
      await save({ ...base, trackingStartDate: startDate, states: mapping, ...scope })
      go('scan')
      await refreshStatus()
    }, 'The settings could not be saved.')

  const scanAgain = () =>
    run(async () => {
      setRetryAfterRunId(latestRegular?.id ?? 0)
      try {
        await startScan()
      } catch (e) {
        setRetryAfterRunId(null)
        throw e
      }
      await refreshStatus()
    }, 'The scan could not be started.')

  function done(to: string) {
    onDone()
    navigate(to)
  }

  const stepIndex = STEPS.findIndex((s) => s.id === step)
  const rows = adoStates ?? []
  const unsorted = countUnsorted(rows, mapping)
  const regularRuns = (runs ?? []).filter((r) => r.kind === 'Regular')
  const latestRegular: ScanRun | undefined = regularRuns[0]
  const firstGoodRun = regularRuns.find((r) => r.result === 'Succeeded')
  const retrying = retryAfterRunId !== null && (latestRegular?.id ?? 0) <= retryAfterRunId
  const regularFailed = !firstGoodRun && !retrying && latestRegular !== undefined

  return (
    <div className="setup">
      <header className="setup__header">
        <span className="navbar__brand">Bug Tracker</span>
        <span className="muted">First-run setup</span>
      </header>
      <div className="setup__body">
        <ol className="steps" aria-label="Setup steps">
          {STEPS.map((s, i) => (
            <li
              key={s.id}
              className={i < stepIndex ? 'steps__item is-done' : i === stepIndex ? 'steps__item is-current' : 'steps__item'}
              aria-current={i === stepIndex ? 'step' : undefined}
            >
              <span className="steps__number">{i + 1}</span>
              {s.label}
            </li>
          ))}
        </ol>

        <section className="setup__panel" aria-labelledby="setup-step-title">
          {loadError && (
            <p className="notice notice--bad" role="alert">
              {loadError}
            </p>
          )}

          {step === 'connection' && (
            <>
              <h1 id="setup-step-title">Connect to your Azure DevOps project</h1>
              <p className="lead">
                Bug Tracker reads bugs, stories and their history. It never changes anything in Azure DevOps.
              </p>
              <ConnectionForm value={connection} hasPat={hasPat} onChange={setConnection} onTested={setConnectionOk} />
              <StepButtons>
                <button
                  type="button"
                  className="button button--primary"
                  disabled={!connectionOk || busy || base === null}
                  onClick={saveConnection}
                >
                  Next
                </button>
              </StepButtons>
            </>
          )}

          {step === 'start' && (
            <>
              <h1 id="setup-step-title">Where tracking starts</h1>
              <p className="lead">
                Bugs created on or after this date are counted. Today is the default; pick an earlier date to read
                history too. History is read one month at a time after the first scan.
              </p>
              <div className="fields">
                <div className="field">
                  <label htmlFor="setup-start">Tracking start date</label>
                  <input
                    id="setup-start"
                    type="date"
                    max={today}
                    value={startDate}
                    onChange={(e) => setStartDate(e.target.value)}
                  />
                </div>
              </div>
              <StepButtons onBack={() => go('connection')}>
                <button
                  type="button"
                  className="button button--primary"
                  disabled={!isSetDate(startDate) || startDate > today}
                  onClick={enterStates}
                >
                  Next
                </button>
              </StepButtons>
            </>
          )}

          {step === 'states' && (
            <>
              <h1 id="setup-step-title">Sort the states</h1>
              <p className="lead">
                These are the states Azure DevOps reports for your bug and story types. Put each into a category so
                the app knows when an item was in development.
              </p>
              <div className="fields fields--inline">
                <div className="field">
                  <label htmlFor="setup-bug-types">Bug types</label>
                  <input id="setup-bug-types" value={bugTypes} onChange={(e) => setBugTypes(e.target.value)} />
                </div>
                <div className="field">
                  <label htmlFor="setup-story-types">Story types</label>
                  <input id="setup-story-types" value={storyTypes} onChange={(e) => setStoryTypes(e.target.value)} />
                </div>
                <div className="field field--actions">
                  <button type="button" className="button" disabled={busy} onClick={saveTypesAndReload}>
                    Use these types
                  </button>
                </div>
              </div>
              {statesError && (
                <div className="notice notice--bad" role="alert">
                  <p>{statesError}</p>
                  <button type="button" className="button button--small" onClick={loadStates}>
                    Try again
                  </button>
                </div>
              )}
              {adoStates === null && !statesError && <p className="muted">Reading states from Azure DevOps…</p>}
              {adoStates !== null && <StateMappingEditor rows={rows} mapping={mapping} onChange={setMapping} />}
              <StepButtons onBack={() => go('start')}>
                {adoStates !== null && unsorted > 0 && (
                  <span className="muted">{unsorted === 1 ? '1 state is' : `${unsorted} states are`} not sorted yet</span>
                )}
                <button
                  type="button"
                  className="button button--primary"
                  disabled={adoStates === null || rows.length === 0 || unsorted > 0}
                  onClick={() => go('scope')}
                >
                  Next
                </button>
              </StepButtons>
            </>
          )}

          {step === 'scope' && (
            <>
              <h1 id="setup-step-title">Choose what counts</h1>
              <p className="lead">Everything here can be changed later in Settings.</p>
              <ScopeEditor value={scope} onChange={setScope} />
              <StepButtons onBack={() => go('states')}>
                <button type="button" className="button button--primary" disabled={busy} onClick={finish}>
                  Save and start scan
                </button>
              </StepButtons>
            </>
          )}

          {step === 'scan' && (
            <>
              <h1 id="setup-step-title">First scan</h1>
              {runsError && (
                <div className="notice notice--bad" role="alert">
                  <p>{runsError}</p>
                  <button type="button" className="button button--small" onClick={() => setRunsRequest((n) => n + 1)}>
                    Try again
                  </button>
                </div>
              )}
              {!firstGoodRun && !regularFailed && (
                <p className="lead scan-wait">
                  <span className="scan-dot scan-dot--busy" aria-hidden="true" />
                  {status.scanning || retrying
                    ? 'Scanning Azure DevOps. This page moves on when the scan finishes.'
                    : 'Waiting for the first scan to start.'}
                </p>
              )}
              {firstGoodRun && (
                <>
                  <p className="lead">
                    The first scan has finished. It read {firstGoodRun.itemsFetched} work items and{' '}
                    {firstGoodRun.revisionsFetched} revisions.
                  </p>
                  {startDate < today && (
                    <p className="hint">
                      History from {formatDate(startDate)} is read one month at a time in the background. Settings
                      shows how far it has got.
                    </p>
                  )}
                  <StepButtons>
                    <button type="button" className="button button--primary" onClick={() => go('developers')}>
                      Choose developers
                    </button>
                  </StepButtons>
                </>
              )}
              {regularFailed && (
                <>
                  <p className="notice notice--bad" role="alert">
                    The first scan did not finish{latestRegular.error ? `: ${latestRegular.error}` : '.'}
                  </p>
                  <StepButtons>
                    <button type="button" className="button" onClick={() => done('/settings')}>
                      Open settings
                    </button>
                    <button type="button" className="button button--primary" disabled={busy} onClick={scanAgain}>
                      Scan again
                    </button>
                  </StepButtons>
                </>
              )}
            </>
          )}

          {step === 'developers' && (
            <>
              <h1 id="setup-step-title">Who are the developers?</h1>
              <p className="lead">
                Tick the people whose work is measured. Analysts and testers are assigned to items too, so they are
                listed here; leave them unticked. Mark which one is you.
              </p>
              <DeveloperPicker />
              <StepButtons>
                <button type="button" className="button button--primary" onClick={() => done('/metrics')}>
                  Finish
                </button>
              </StepButtons>
            </>
          )}

          {error && (
            <p className="notice notice--bad" role="alert">
              {error}
            </p>
          )}
        </section>
      </div>
    </div>
  )
}

function StepButtons({ onBack, children }: { onBack?: () => void; children: ReactNode }) {
  return (
    <div className="step-buttons">
      {onBack && (
        <button type="button" className="button button--quiet" onClick={onBack}>
          Back
        </button>
      )}
      <span className="step-buttons__spacer" />
      {children}
    </div>
  )
}
