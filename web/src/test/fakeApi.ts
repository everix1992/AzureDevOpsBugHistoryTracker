import { vi } from 'vitest'
import type { SettingsDto, StatusDto, TrackerSettings } from '../api/types'

export interface FakeCall {
  method: string
  path: string
  url: string
  headers: Record<string, string>
  body: unknown
}

export interface FakeReply {
  status?: number
  body?: unknown
}

/** A route answers with a fixed body (status 200) or a function of the call. */
export type FakeRoute = ((call: FakeCall) => FakeReply) | object | string | number | boolean

/**
 * Stubs global fetch. Routes are keyed "METHOD /path" (no query string). An unknown route answers 404, so a
 * missing stub shows up as an error in the UI rather than a hang.
 */
export function fakeApi(routes: Record<string, FakeRoute>) {
  const calls: FakeCall[] = []
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    const path = url.split('?')[0]
    const headers = { ...((init?.headers as Record<string, string> | undefined) ?? {}) }
    const body = typeof init?.body === 'string' ? JSON.parse(init.body) : undefined
    const call = { method, path, url, headers, body }
    calls.push(call)

    const route = routes[`${method} ${path}`]
    const reply: FakeReply =
      route === undefined
        ? { status: 404, body: { error: `No fake for ${method} ${path}` } }
        : typeof route === 'function'
          ? (route as (c: FakeCall) => FakeReply)(call)
          : { body: route }
    const status = reply.status ?? 200
    const text = reply.body === undefined || reply.body === null ? null : JSON.stringify(reply.body)
    return new Response(status === 204 ? null : text, {
      status,
      headers: { 'Content-Type': 'application/json' },
    })
  })
  vi.stubGlobal('fetch', fetchMock)
  return {
    calls,
    fetchMock,
    callsTo: (method: string, path: string) => calls.filter((c) => c.method === method && c.path === path),
  }
}

export function makeSettings(overrides: Partial<TrackerSettings> = {}): TrackerSettings {
  return {
    projectUrl: '',
    trackingStartDate: '0001-01-01',
    bugTypes: ['Bug'],
    storyTypes: ['User Story'],
    states: {},
    iterationRootPath: '',
    includedAreaPaths: [],
    excludedAreaPaths: [],
    excludedAncestorIds: [],
    notADefectReasons: [],
    requireCreatedBeforeBug: true,
    preferSameParent: true,
    provisionalSprintCount: 2,
    estimateField: 'Microsoft.VSTS.Scheduling.StoryPoints',
    scanIntervalMinutes: 60,
    maxRequestsPerMinute: 120,
    port: 5088,
    startWithWindows: false,
    ...overrides,
  }
}

export function makeStatus(overrides: Partial<StatusDto> = {}): StatusDto {
  return {
    configured: false,
    hasPat: false,
    scanning: false,
    lastScan: null,
    backfill: { pending: false, nextMonth: null, until: null, cancelled: false },
    unmappedStates: [],
    demo: false,
    ...overrides,
  }
}

export const DEMO_PROJECT_URL = 'https://dev.azure.com/contoso-demo/Demo'

export function configuredSettings(overrides: Partial<TrackerSettings> = {}): SettingsDto {
  return {
    settings: makeSettings({
      projectUrl: DEMO_PROJECT_URL,
      trackingStartDate: '2026-06-01',
      states: {
        Bug: { New: 'New', Active: 'InDevelopment', Closed: 'Closed' },
        'User Story': { New: 'New', Active: 'InDevelopment', Closed: 'Closed' },
      },
      ...overrides,
    }),
    hasPat: true,
  }
}
