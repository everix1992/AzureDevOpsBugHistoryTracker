import { useEffect, useRef, useState, type ReactNode } from 'react'
import {
  ApiError,
  cancelBackfill,
  getAdoStates,
  getReasons,
  getScans,
  getSettings,
  resumeBackfill,
  REVIEW_EXPORT_URL,
  saveSettings,
  startBackfill,
} from '../api/client'
import type { ScanRun, StatusDto, TrackerSettings, TypeStatesDto } from '../api/types'
import ConnectionForm from '../components/ConnectionForm'
import DeveloperPicker from '../components/DeveloperPicker'
import ScopeEditor from '../components/ScopeEditor'
import StateMappingEditor, { type TypeRows } from '../components/StateMappingEditor'
import { formatDate, formatDateTime, formatMonth } from '../dates'

interface Props {
  status: StatusDto
  refreshStatus: () => Promise<void>
}

const SECTIONS = [
  { id: 'connection', label: 'Connection' },
  { id: 'scanning', label: 'Scanning' },
  { id: 'history', label: 'Tracking and history' },
  { id: 'types', label: 'Work item types' },
  { id: 'states', label: 'State mapping' },
  { id: 'scope', label: 'Scope' },
  { id: 'rules', label: 'Attribution rules' },
  { id: 'developers', label: 'Developers' },
  { id: 'windows', label: 'Windows' },
  { id: 'scan-log', label: 'Scan log' },
  { id: 'review-log', label: 'Review log' },
]

const errorText = (e: unknown, fallback: string) => (e instanceof ApiError ? e.message : fallback)

const splitList = (text: string) =>
  text
    .split(',')
    .map((t) => t.trim())
    .filter((t) => t.length > 0)

const needsReset = (e: unknown) =>
  e instanceof ApiError &&
  e.status === 409 &&
  typeof e.body === 'object' &&
  e.body !== null &&
  (e.body as { needsReset?: unknown }).needsReset === true

/** Rows for every tracked type: what Azure DevOps reports, plus saved and unmapped states it no longer lists. */
function stateRows(settings: TrackerSettings, ado: TypeStatesDto[] | null, status: StatusDto): TypeRows[] {
  const types = [...new Set([...settings.bugTypes, ...settings.storyTypes])]
  return types.map((type) => {
    const rows = new Map<string, boolean>()
    const fromAdo = ado?.find((t) => t.type.toLowerCase() === type.toLowerCase())
    for (const s of fromAdo?.states ?? []) rows.set(s.name, s.historicalOnly)
    const extra = [
      ...Object.keys(settings.states[type] ?? {}),
      ...status.unmappedStates.filter((u) => u.type.toLowerCase() === type.toLowerCase()).map((u) => u.state),
    ]
    for (const name of extra) if (!rows.has(name)) rows.set(name, fromAdo !== undefined)
    return { type, states: [...rows].map(([name, historicalOnly]) => ({ name, historicalOnly })) }
  })
}

interface Loaded {
  saved: TrackerSettings
  draft: TrackerSettings
  bugTypes: string
  storyTypes: string
}

function loaded(settings: TrackerSettings): Loaded {
  return {
    saved: settings,
    draft: settings,
    bugTypes: settings.bugTypes.join(', '),
    storyTypes: settings.storyTypes.join(', '),
  }
}

export default function SettingsPage({ status, refreshStatus }: Props) {
  const [form, setForm] = useState<Loaded | null>(null)
  const [formKey, setFormKey] = useState(0)
  const [hasPat, setHasPat] = useState(false)
  const [pat, setPat] = useState('')
  const [loadError, setLoadError] = useState<string | null>(null)
  const [reasons, setReasons] = useState<string[]>([])
  const [reasonsError, setReasonsError] = useState<string | null>(null)
  const [scans, setScans] = useState<ScanRun[]>([])
  const [scansError, setScansError] = useState<string | null>(null)
  const [adoStates, setAdoStates] = useState<TypeStatesDto[] | null>(null)
  const [adoError, setAdoError] = useState<string | null>(null)
  const [saving, setSaving] = useState(false)
  const [notice, setNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [confirmReset, setConfirmReset] = useState(false)
  const [offerBackfill, setOfferBackfill] = useState(false)
  const [backfillBusy, setBackfillBusy] = useState(false)

  useEffect(() => {
    let live = true
    getSettings()
      .then((dto) => {
        if (!live) return
        setForm(loaded(dto.settings))
        setHasPat(dto.hasPat)
      })
      .catch((e: unknown) => live && setLoadError(errorText(e, 'The settings could not be read.')))
    getReasons()
      .then((list) => live && setReasons(list))
      .catch((e: unknown) => live && setReasonsError(errorText(e, 'The closing reasons could not be read.')))
    getAdoStates()
      .then((list) => live && setAdoStates(list))
      .catch((e: unknown) => live && setAdoError(errorText(e, 'Azure DevOps could not be reached.')))
    return () => {
      live = false
    }
  }, [])

  const lastScanId = status.lastScan?.id
  useEffect(() => {
    let live = true
    getScans()
      .then((list) => {
        if (!live) return
        setScans(list)
        setScansError(null)
      })
      .catch((e: unknown) => live && setScansError(errorText(e, 'The scan log could not be read.')))
    return () => {
      live = false
    }
  }, [lastScanId])

  if (loadError) return <p className="notice notice--bad" role="alert">{loadError}</p>
  if (!form) return <p className="muted page-loading">Loading settings…</p>

  const { saved, draft } = form
  const edit = (change: Partial<TrackerSettings>) => setForm({ ...form, draft: { ...draft, ...change } })
  const current: TrackerSettings = {
    ...draft,
    bugTypes: splitList(form.bugTypes),
    storyTypes: splitList(form.storyTypes),
  }
  const dirty = JSON.stringify(current) !== JSON.stringify(saved) || pat.trim().length > 0
  const numbersValid = [current.scanIntervalMinutes, current.maxRequestsPerMinute, current.provisionalSprintCount].every(
    Number.isFinite,
  )

  async function save(resetData: boolean) {
    setSaving(true)
    setError(null)
    setNotice(null)
    try {
      const result = await saveSettings({
        settings: current,
        ...(pat.trim() ? { pat: pat.trim() } : {}),
        ...(resetData ? { resetData: true } : {}),
      })
      setPat('')
      setConfirmReset(false)
      setForm(loaded(result.settings))
      setFormKey((k) => k + 1)
      setHasPat(result.hasPat)
      setOfferBackfill(result.backfillSuggested)
      setNotice(resetData ? 'Saved. Stored data was cleared and a scan of the new project has started.' : 'Saved.')
      void refreshStatus()
      getAdoStates()
        .then((list) => {
          setAdoStates(list)
          setAdoError(null)
        })
        .catch((e: unknown) => setAdoError(errorText(e, 'Azure DevOps could not be reached.')))
    } catch (e) {
      if (needsReset(e)) setConfirmReset(true)
      else setError(errorText(e, 'The settings were not saved.'))
    } finally {
      setSaving(false)
    }
  }

  function keepProject() {
    setConfirmReset(false)
    edit({ projectUrl: saved.projectUrl })
  }

  async function backfillAction(action: () => Promise<unknown>, fallback: string) {
    setBackfillBusy(true)
    setError(null)
    try {
      await action()
      await refreshStatus()
    } catch (e) {
      setError(errorText(e, fallback))
    } finally {
      setBackfillBusy(false)
    }
  }

  const acceptBackfill = () =>
    backfillAction(async () => {
      await startBackfill()
      setOfferBackfill(false)
      setNotice('History scan requested.')
    }, 'The history scan could not be started.')

  const rows = stateRows(current, adoStates, status)
  const knownReasons = [...new Set([...reasons, ...draft.notADefectReasons])].sort()
  const { backfill } = status

  return (
    <div className="settings">
      <nav className="settings__index" aria-label="Settings sections">
        <ul>
          {SECTIONS.map((s) => (
            <li key={s.id}>
              <a href={`#${s.id}`}>{s.label}</a>
            </li>
          ))}
        </ul>
      </nav>

      <div className="settings__main">
        <h1>Settings</h1>

        <Section id="connection" title="Connection">
          <ConnectionForm
            value={{ projectUrl: draft.projectUrl, pat }}
            hasPat={hasPat}
            onChange={(v) => {
              setPat(v.pat)
              // A confirmed reset applies to the URL the dialog was opened for, never to a later edit.
              if (v.projectUrl !== draft.projectUrl) setConfirmReset(false)
              edit({ projectUrl: v.projectUrl })
            }}
          />
          <p className="hint">Changing the project clears the data stored for the current one. You will be asked first.</p>
        </Section>

        <Section id="scanning" title="Scanning">
          <div className="fields fields--inline">
            <NumberField
              label="Scan every"
              unit="minutes"
              min={5}
              max={1440}
              value={draft.scanIntervalMinutes}
              onChange={(n) => edit({ scanIntervalMinutes: n })}
            />
            <NumberField
              label="Request limit"
              unit="per minute"
              min={10}
              max={600}
              value={draft.maxRequestsPerMinute}
              onChange={(n) => edit({ maxRequestsPerMinute: n })}
            />
          </div>
          <p className="hint">
            Azure DevOps limits each user, so a heavy scan slows your own use of it. The scan log counts every pause;
            lower the limit if pauses keep appearing.
          </p>
        </Section>

        <Section id="history" title="Tracking and history">
          <div className="fields">
            <div className="field">
              <label htmlFor="settings-start">Tracking start date</label>
              <input
                id="settings-start"
                type="date"
                value={draft.trackingStartDate}
                onChange={(e) => edit({ trackingStartDate: e.target.value })}
              />
              <p className="hint">Bugs created before this date are not counted. An earlier date reads that history.</p>
            </div>
          </div>
          <div className="backfill">
            {!backfill.pending && <p className="muted">No history scan is waiting.</p>}
            {backfill.pending && !backfill.cancelled && (
              <>
                <p>
                  <span className="scan-dot scan-dot--busy" aria-hidden="true" /> Reading history:{' '}
                  {backfill.nextMonth ? `next month is ${formatMonth(backfill.nextMonth)}` : 'starting'}
                  {backfill.until ? `, up to ${formatDate(backfill.until)}` : ''}.
                </p>
                <button
                  type="button"
                  className="button button--small"
                  disabled={backfillBusy}
                  onClick={() => backfillAction(cancelBackfill, 'The history scan could not be paused.')}
                >
                  Pause history scan
                </button>
              </>
            )}
            {backfill.pending && backfill.cancelled && (
              <>
                <p>
                  History scan paused
                  {backfill.nextMonth ? ` at ${formatMonth(backfill.nextMonth)}` : ''}. It continues from there when
                  resumed.
                </p>
                <button
                  type="button"
                  className="button button--small"
                  disabled={backfillBusy}
                  onClick={() => backfillAction(resumeBackfill, 'The history scan could not be resumed.')}
                >
                  Resume history scan
                </button>
              </>
            )}
          </div>
        </Section>

        <Section id="types" title="Work item types">
          <div className="fields fields--inline">
            <div className="field">
              <label htmlFor="settings-bug-types">Bug types</label>
              <input
                id="settings-bug-types"
                value={form.bugTypes}
                onChange={(e) => setForm({ ...form, bugTypes: e.target.value })}
              />
            </div>
            <div className="field">
              <label htmlFor="settings-story-types">Story types</label>
              <input
                id="settings-story-types"
                value={form.storyTypes}
                onChange={(e) => setForm({ ...form, storyTypes: e.target.value })}
              />
            </div>
          </div>
          <div className="fields">
            <div className="field">
              <label htmlFor="settings-estimate">Estimate field</label>
              <input
                id="settings-estimate"
                spellCheck={false}
                value={draft.estimateField}
                onChange={(e) => edit({ estimateField: e.target.value })}
              />
            </div>
          </div>
          <p className="hint">
            Separate types with commas. Items of a new type were never stored, so after saving you are offered a
            scan of the history.
          </p>
        </Section>

        <Section id="states" title="State mapping">
          {status.unmappedStates.length > 0 && (
            <div className="notice notice--warn">
              <p>
                {status.unmappedStates.length === 1 ? 'This state appears' : 'These states appear'} on stored items
                but have no category. The items still count; sort the states so they are placed correctly.
              </p>
              <ul className="inline-list">
                {status.unmappedStates.map((u) => (
                  <li key={`${u.type}/${u.state}`}>
                    {u.type}: <strong>{u.state}</strong>
                  </li>
                ))}
              </ul>
            </div>
          )}
          {adoError && (
            <p className="notice notice--bad">
              {adoError} Showing the saved mapping and the states found in stored items.
            </p>
          )}
          <StateMappingEditor rows={rows} mapping={draft.states} onChange={(states) => edit({ states })} />
        </Section>

        <Section id="scope" title="Scope">
          <ScopeEditor
            key={formKey}
            value={draft}
            onChange={(scope) =>
              edit({
                iterationRootPath: scope.iterationRootPath,
                includedAreaPaths: scope.includedAreaPaths,
                excludedAreaPaths: scope.excludedAreaPaths,
                excludedAncestorIds: scope.excludedAncestorIds,
              })
            }
          />
        </Section>

        <Section id="rules" title="Attribution rules">
          <fieldset className="fieldset">
            <legend>Not-a-defect reasons</legend>
            <p className="hint">A bug closed with one of these reasons is not counted.</p>
            {reasonsError && (
              <p className="notice notice--bad" role="alert">
                {reasonsError}
              </p>
            )}
            {!reasonsError && knownReasons.length === 0 && (
              <p className="muted">No closing reasons found on stored bugs yet. They appear after a scan.</p>
            )}
            <ul className="checks">
              {knownReasons.map((reason) => (
                <li key={reason}>
                  <label>
                    <input
                      type="checkbox"
                      checked={draft.notADefectReasons.includes(reason)}
                      onChange={(e) =>
                        edit({
                          notADefectReasons: e.target.checked
                            ? [...draft.notADefectReasons, reason]
                            : draft.notADefectReasons.filter((r) => r !== reason),
                        })
                      }
                    />
                    {reason}
                    {!reasons.includes(reason) && <span className="tag">not on stored bugs</span>}
                  </label>
                </li>
              ))}
            </ul>
          </fieldset>
          <ul className="checks">
            <li>
              <label>
                <input
                  type="checkbox"
                  checked={draft.requireCreatedBeforeBug}
                  onChange={(e) => edit({ requireCreatedBeforeBug: e.target.checked })}
                />
                Only blame stories created before the bug
              </label>
            </li>
            <li>
              <label>
                <input
                  type="checkbox"
                  checked={draft.preferSameParent}
                  onChange={(e) => edit({ preferSameParent: e.target.checked })}
                />
                When several stories are linked, keep those under the bug's parent
              </label>
            </li>
          </ul>
          <div className="fields fields--inline">
            <NumberField
              label="Provisional sprints"
              unit="most recent"
              min={0}
              max={52}
              value={draft.provisionalSprintCount}
              onChange={(n) => edit({ provisionalSprintCount: n })}
            />
          </div>
          <p className="hint">Bugs against recent sprints are still arriving, so those sprints are shaded on charts.</p>
        </Section>

        <Section id="developers" title="Developers">
          <p className="hint">Changes here are saved at once.</p>
          <DeveloperPicker />
        </Section>

        <Section id="windows" title="Windows">
          <label className="check">
            <input
              type="checkbox"
              checked={draft.startWithWindows}
              onChange={(e) => edit({ startWithWindows: e.target.checked })}
            />
            Start Bug Tracker when I sign in to Windows
          </label>
        </Section>

        <Section id="scan-log" title="Scan log">
          {scansError && (
            <p className="notice notice--bad" role="alert">
              {scansError}
            </p>
          )}
          {!(scansError && scans.length === 0) && <ScanLog scans={scans} />}
        </Section>

        <Section id="review-log" title="Review log">
          <p>
            <a className="button button--small" href={REVIEW_EXPORT_URL} download="review-log.json">
              Export review log (JSON)
            </a>
          </p>
          <p className="hint">Every review decision with the candidates shown at the time.</p>
        </Section>
      </div>

      <div className="save-bar">
        {offerBackfill && (
          <div className="save-bar__offer" role="status">
            <span>
              The work item types changed. Read the history again from {formatDate(saved.trackingStartDate)} so the
              stored bugs and stories match?
            </span>
            <button type="button" className="button button--small" disabled={backfillBusy} onClick={acceptBackfill}>
              Rescan history
            </button>
            <button type="button" className="button button--small button--quiet" onClick={() => setOfferBackfill(false)}>
              Not now
            </button>
          </div>
        )}
        {confirmReset && (
          <ResetDialog
            busy={saving}
            onConfirm={() => save(true)}
            onCancel={keepProject}
          />
        )}
        <div className="save-bar__row">
          {error && (
            <span className="save-bar__error" role="alert">
              {error}
            </span>
          )}
          {notice && !dirty && !error && <span className="save-bar__notice">{notice}</span>}
          {dirty && !error && <span className="muted">Unsaved changes</span>}
          <span className="step-buttons__spacer" />
          <button
            type="button"
            className="button button--primary"
            disabled={!dirty || !numbersValid || saving || confirmReset}
            onClick={() => save(false)}
          >
            Save changes
          </button>
        </div>
      </div>
    </div>
  )
}

function Section({ id, title, children }: { id: string; title: string; children: ReactNode }) {
  return (
    <section id={id} className="settings__section" aria-labelledby={`${id}-title`}>
      <h2 id={`${id}-title`}>{title}</h2>
      {children}
    </section>
  )
}

function NumberField(props: {
  label: string
  unit: string
  min: number
  max: number
  value: number
  onChange: (n: number) => void
}) {
  const id = `number-${props.label.toLowerCase().replace(/\W+/g, '-')}`
  return (
    <div className="field">
      <label htmlFor={id}>{props.label}</label>
      <span className="with-unit">
        <input
          id={id}
          type="number"
          inputMode="numeric"
          min={props.min}
          max={props.max}
          value={Number.isFinite(props.value) ? props.value : ''}
          onChange={(e) => props.onChange(e.target.valueAsNumber)}
        />
        <span className="muted">{props.unit}</span>
      </span>
      <span className="hint">
        {props.min} to {props.max}
      </span>
    </div>
  )
}

function ResetDialog({ busy, onConfirm, onCancel }: { busy: boolean; onConfirm: () => void; onCancel: () => void }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  useEffect(() => cancelRef.current?.focus(), [])
  return (
    <div className="reset-dialog" role="alertdialog" aria-labelledby="reset-title" aria-describedby="reset-body">
      <h2 id="reset-title">Switch to a different project?</h2>
      <p id="reset-body">
        Saving a new project URL clears everything stored for the current project: work items and their history,
        sprints, people and the developer list, attributions, review decisions, spot-checks, notes and the scan log.
        Settings are kept. The new project is then scanned from the tracking start date.
      </p>
      <div className="step-buttons">
        <button type="button" className="button" ref={cancelRef} onClick={onCancel}>
          Keep the current project
        </button>
        <span className="step-buttons__spacer" />
        <button type="button" className="button button--danger" disabled={busy} onClick={onConfirm}>
          Clear data and switch project
        </button>
      </div>
    </div>
  )
}

function ScanLog({ scans }: { scans: ScanRun[] }) {
  if (scans.length === 0) return <p className="muted">No scans have run yet.</p>
  return (
    <div className="scroll-table">
      <table className="table table--numeric">
        <thead>
          <tr>
            <th scope="col">Started</th>
            <th scope="col">Kind</th>
            <th scope="col">Result</th>
            <th scope="col" className="num">Items</th>
            <th scope="col" className="num">Revisions</th>
            <th scope="col">Detail</th>
          </tr>
        </thead>
        <tbody>
          {scans.map((s) => (
            <tr key={s.id} className={s.result === 'Succeeded' ? undefined : 'is-failed'}>
              <td>{formatDateTime(s.startedUtc)}</td>
              <td>{s.kind === 'Backfill' ? 'History' : 'Regular'}</td>
              <td>{RESULT_LABELS[s.result]}</td>
              <td className="num">{s.itemsFetched}</td>
              <td className="num">{s.revisionsFetched}</td>
              <td className="scan-log__detail">{[s.error, s.detail].filter(Boolean).join(' ')}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

const RESULT_LABELS: Record<ScanRun['result'], string> = {
  Succeeded: 'Succeeded',
  Failed: 'Failed',
  AuthFailed: 'PAT rejected',
  Cancelled: 'Stopped',
}
