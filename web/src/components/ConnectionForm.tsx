import { useId, useState } from 'react'
import { ApiError, testConnection } from '../api/client'
import type { ConnectionTestDto } from '../api/types'

export const PAT_SCOPE_TEXT = 'Create a personal access token in Azure DevOps with only the Work Items (Read) scope.'

export interface ConnectionValue {
  projectUrl: string
  pat: string
}

interface Props {
  value: ConnectionValue
  /** A PAT is already stored; an empty field keeps it. */
  hasPat: boolean
  onChange: (value: ConnectionValue) => void
  /** Called with true after a passing test, and with false whenever the result no longer applies. */
  onTested?: (ok: boolean) => void
}

type Outcome = { ok: true } | { ok: false; message: string }

function explain(result: ConnectionTestDto): Outcome {
  switch (result.kind) {
    case 'Ok':
      return { ok: true }
    case 'Auth':
      return {
        ok: false,
        message:
          'Azure DevOps did not accept this PAT. Check that it has not expired and that it has the Work Items (Read) scope.',
      }
    case 'BadUrl':
      return {
        ok: false,
        message:
          'Use the project URL itself: https://dev.azure.com/{organisation}/{project}, or https://{organisation}.visualstudio.com/{project}. A team name after the project is not accepted.',
      }
    default:
      return { ok: false, message: `Azure DevOps could not be reached: ${result.error ?? 'no detail was given.'}` }
  }
}

export default function ConnectionForm({ value, hasPat, onChange, onTested }: Props) {
  const id = useId()
  const [testing, setTesting] = useState(false)
  const [outcome, setOutcome] = useState<Outcome | null>(null)

  function change(next: ConnectionValue) {
    setOutcome(null)
    onTested?.(false)
    onChange(next)
  }

  async function test() {
    setTesting(true)
    setOutcome(null)
    try {
      const result = explain(
        await testConnection({ projectUrl: value.projectUrl.trim(), pat: value.pat.trim() || null }),
      )
      setOutcome(result)
      onTested?.(result.ok)
    } catch (e) {
      setOutcome({ ok: false, message: e instanceof ApiError ? e.message : 'The test could not be run.' })
      onTested?.(false)
    } finally {
      setTesting(false)
    }
  }

  const canTest = value.projectUrl.trim().length > 0 && (value.pat.trim().length > 0 || hasPat) && !testing

  return (
    <div className="fields">
      <div className="field">
        <label htmlFor={`${id}-url`}>Project URL</label>
        <input
          id={`${id}-url`}
          type="url"
          inputMode="url"
          spellCheck={false}
          placeholder="https://dev.azure.com/contoso-demo/Demo"
          value={value.projectUrl}
          onChange={(e) => change({ ...value, projectUrl: e.target.value })}
        />
      </div>
      <div className="field">
        <label htmlFor={`${id}-pat`}>Personal access token</label>
        <input
          id={`${id}-pat`}
          type="password"
          autoComplete="off"
          spellCheck={false}
          placeholder={hasPat ? 'Saved. Leave empty to keep it.' : ''}
          value={value.pat}
          onChange={(e) => change({ ...value, pat: e.target.value })}
        />
        <p className="hint">{PAT_SCOPE_TEXT}</p>
        <p className="hint">The PAT is kept in Windows Credential Manager, never in a file or log.</p>
      </div>
      <div className="field field--actions">
        <button type="button" className="button" onClick={test} disabled={!canTest}>
          {testing ? 'Testing…' : 'Test connection'}
        </button>
        {outcome?.ok === true && (
          <p className="notice notice--ok" role="status">
            Connected. Azure DevOps accepted the PAT for this project.
          </p>
        )}
        {outcome?.ok === false && (
          <p className="notice notice--bad" role="alert">
            {outcome.message}
          </p>
        )}
      </div>
    </div>
  )
}
