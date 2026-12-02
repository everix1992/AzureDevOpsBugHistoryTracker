import { describe, expect, it } from 'vitest'
import { fakeApi, makeSettings, makeStatus } from '../test/fakeApi'
import { ApiError, getAdoStates, getStatus, saveSettings, startScan, updatePerson } from './client'

describe('client', () => {
  it('GET sends no custom header', async () => {
    const api = fakeApi({ 'GET /api/status': makeStatus() })

    await getStatus()

    expect(api.fetchMock).toHaveBeenCalledTimes(1)
    expect(api.fetchMock.mock.calls[0][0]).toBe('/api/status')
    const init = api.fetchMock.mock.calls[0][1] as RequestInit | undefined
    expect(new Headers(init?.headers).has('X-BugTracker')).toBe(false)
  })

  it('PUT sends header and JSON', async () => {
    const settings = makeSettings({ projectUrl: 'https://dev.azure.com/contoso-demo/Demo' })
    const api = fakeApi({
      'PUT /api/settings': { settings, hasPat: true, backfillSuggested: false },
    })

    await saveSettings({ settings, pat: null })

    const [url, init] = api.fetchMock.mock.calls[0] as [string, RequestInit]
    expect(url).toBe('/api/settings')
    expect(init.method).toBe('PUT')
    const headers = new Headers(init.headers)
    expect(headers.get('X-BugTracker')).toBe('1')
    expect(headers.get('Content-Type')).toBe('application/json')
    expect(JSON.parse(init.body as string)).toEqual({ settings, pat: null })
  })

  it('sends the header on a POST without a body', async () => {
    const api = fakeApi({ 'POST /api/scan': () => ({ status: 202 }) })

    await startScan()

    const init = api.fetchMock.mock.calls[0][1] as RequestInit
    expect(init.method).toBe('POST')
    expect(new Headers(init.headers).get('X-BugTracker')).toBe('1')
  })

  it('reads Azure DevOps states with a guarded POST', async () => {
    const api = fakeApi({ 'POST /api/ado/states': [] })

    await getAdoStates()

    const init = api.fetchMock.mock.calls[0][1] as RequestInit
    expect(init.method).toBe('POST')
    expect(new Headers(init.headers).get('X-BugTracker')).toBe('1')
  })

  it('escapes the person key in the path', async () => {
    const api = fakeApi({
      'PUT /api/people/dev-a%40example.test': {
        key: 'dev-a@example.test',
        displayName: 'Developer A',
        isDeveloper: true,
        isActive: true,
        isMe: false,
        seenInDevelopment: true,
      },
    })

    await updatePerson('dev-a@example.test', { isDeveloper: true, isActive: true, isMe: false })

    expect(api.calls[0].path).toBe('/api/people/dev-a%40example.test')
  })

  it('throws ApiError with server message', async () => {
    fakeApi({ 'PUT /api/settings': () => ({ status: 400, body: { error: 'bad url' } }) })

    const failure = await saveSettings({ settings: makeSettings() }).catch((e: unknown) => e)

    expect(failure).toBeInstanceOf(ApiError)
    expect((failure as ApiError).message).toBe('bad url')
    expect((failure as ApiError).status).toBe(400)
  })

  it('throws ApiError for an empty error body', async () => {
    fakeApi({ 'POST /api/scan': () => ({ status: 403 }) })

    const failure = await startScan().catch((e: unknown) => e)

    expect(failure).toBeInstanceOf(ApiError)
    expect((failure as ApiError).status).toBe(403)
  })
})
