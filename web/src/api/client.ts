import type {
  BackfillDto,
  BlindReviewDetailDto,
  CandidateDto,
  ConnectionTestDto,
  ConnectionTestRequest,
  LookupRequest,
  MetricsQuery,
  MetricsResult,
  Note,
  NoteRequest,
  PersonDto,
  PersonUpdateRequest,
  ReviewDetailDto,
  ReviewExportEntry,
  ReviewListDto,
  ReviewListQuery,
  ReviewRequest,
  ReviewRow,
  SavedSettingsDto,
  ScanRun,
  SettingsDto,
  SettingsRequest,
  SpotCheckStatDto,
  Sprint,
  StatusDto,
  TypeStatesDto,
} from './types'

/** A non-2xx answer. `message` is the server's `error` text when it sent one; `body` is the parsed JSON, if any. */
export class ApiError extends Error {
  readonly status: number
  readonly body: unknown

  constructor(status: number, message: string, body: unknown) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.body = body
  }
}

/** The server refuses every non-GET request without this header (a cross-site form cannot set it). */
export const GUARD_HEADER = 'X-BugTracker'

export const REVIEW_EXPORT_URL = '/api/review/export'

type Method = 'GET' | 'POST' | 'PUT' | 'DELETE'

async function request<T>(method: Method, path: string, body?: unknown): Promise<T> {
  let response: Response
  if (method === 'GET') {
    response = await fetch(path)
  } else {
    const headers: Record<string, string> = { [GUARD_HEADER]: '1' }
    const init: RequestInit = { method, headers }
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json'
      init.body = JSON.stringify(body)
    }
    response = await fetch(path, init)
  }

  const parsed = await readJson(response)
  if (!response.ok) {
    const serverMessage =
      parsed !== null && typeof parsed === 'object' && 'error' in parsed && typeof parsed.error === 'string'
        ? parsed.error
        : null
    throw new ApiError(response.status, serverMessage ?? `The request failed (HTTP ${response.status}).`, parsed)
  }
  return parsed as T
}

async function readJson(response: Response): Promise<unknown> {
  const text = await response.text()
  if (text.length === 0) return null
  try {
    return JSON.parse(text)
  } catch {
    return null
  }
}

function query(params: Record<string, string | number | boolean | undefined>): string {
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== '') search.set(key, String(value))
  }
  const text = search.toString()
  return text.length > 0 ? `?${text}` : ''
}

// Status and scanning

export const getStatus = () => request<StatusDto>('GET', '/api/status')

/** Answers 409 when a scan is already running or the app is not configured. */
export const startScan = () => request<null>('POST', '/api/scan')

/** The 50 most recent scan runs, newest first. */
export const getScans = () => request<ScanRun[]>('GET', '/api/scans')

export const cancelBackfill = () => request<BackfillDto>('POST', '/api/backfill/cancel')

export const resumeBackfill = () => request<BackfillDto>('POST', '/api/backfill/resume')

// Settings

export const getSettings = () => request<SettingsDto>('GET', '/api/settings')

/** Answers 409 with `{ needsReset: true }` when the project URL changes over stored data and `resetData` is not set. */
export const saveSettings = (body: SettingsRequest) => request<SavedSettingsDto>('PUT', '/api/settings', body)

/** Backfills history from the tracking start date. */
export const startBackfill = () => request<BackfillDto>('POST', '/api/backfill/start')

export const testConnection = (body: ConnectionTestRequest) =>
  request<ConnectionTestDto>('POST', '/api/connection/test', body)

/**
 * States of every bug and story type, read from Azure DevOps with the stored URL and token. A POST because it calls
 * Azure DevOps. 409 until both are saved; 502 when Azure DevOps refuses or cannot be reached.
 */
export const getAdoStates = () => request<TypeStatesDto[]>('POST', '/api/ado/states')

/** Closing reasons found on stored bugs, sorted. */
export const getReasons = () => request<string[]>('GET', '/api/settings/reasons')

// People

export const getPeople = () => request<PersonDto[]>('GET', '/api/people')

export const updatePerson = (key: string, body: PersonUpdateRequest) =>
  request<PersonDto>('PUT', `/api/people/${encodeURIComponent(key)}`, body)

// Review

export const getReviewList = (q: ReviewListQuery = {}) =>
  request<ReviewListDto>('GET', `/api/review${query({ ...q })}`)

export const getReviewDetail = (bugId: number) => request<ReviewDetailDto>('GET', `/api/review/${bugId}`)

export const getBlindReviewDetail = (bugId: number) =>
  request<BlindReviewDetailDto>('GET', `/api/review/${bugId}${query({ blind: true })}`)

export const loadSiblings = (bugId: number) => request<ReviewDetailDto>('POST', `/api/review/${bugId}/siblings`)

export const lookupCandidate = (bugId: number, body: LookupRequest) =>
  request<CandidateDto>('POST', `/api/review/${bugId}/lookup`, body)

export const saveReview = (bugId: number, body: ReviewRequest) =>
  request<ReviewRow>('PUT', `/api/review/${bugId}`, body)

/** Draws a blind spot-check sample; the rows hide status, rule and shares. */
export const drawSpotCheck = (take?: number) =>
  request<ReviewRow[]>('POST', `/api/review/spotcheck${query({ take })}`)

export const getSpotCheckStats = () => request<SpotCheckStatDto[]>('GET', '/api/review/spotcheck/stats')

export const getReviewExport = () => request<ReviewExportEntry[]>('GET', REVIEW_EXPORT_URL)

// Metrics, sprints and notes

export const getMetrics = (q: MetricsQuery = {}) =>
  request<MetricsResult>(
    'GET',
    `/api/metrics${query({
      fromSprintId: q.fromSprintId,
      toSprintId: q.toSprintId,
      developers: q.developers?.join(','),
      filter: q.filter,
      includeInactive: q.includeInactive,
      followUpDays: q.followUpDays,
    })}`,
  )

export const getSprints = () => request<Sprint[]>('GET', '/api/sprints')

export const getNotes = () => request<Note[]>('GET', '/api/notes')

export const addNote = (body: NoteRequest) => request<Note>('POST', '/api/notes', body)

export const deleteNote = (id: number) => request<null>('DELETE', `/api/notes/${id}`)
