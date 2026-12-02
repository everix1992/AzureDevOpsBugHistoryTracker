import { render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PersonDto } from '../api/types'
import DeveloperPicker from './DeveloperPicker'

const person = (key: string, displayName: string): PersonDto => ({
  key,
  displayName,
  isDeveloper: false,
  isActive: true,
  isMe: false,
  seenInDevelopment: true,
})

const PEOPLE = [person('dev-a@example.test', 'Developer A'), person('dev-b@example.test', 'Developer B')]

const json = (body: unknown) => new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' } })

/** Answers GET at once and holds each PUT until the test releases it by person key. */
function holdSaves() {
  const release = new Map<string, () => void>()
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if ((init?.method ?? 'GET') === 'GET') return json(PEOPLE)
      const key = decodeURIComponent(String(input).split('/').pop()!)
      const saved = { ...PEOPLE.find((p) => p.key === key)!, ...JSON.parse(String(init!.body)) }
      return new Promise<Response>((resolve) => release.set(key, () => resolve(json(saved))))
    }),
  )
  return release
}

describe('DeveloperPicker', () => {
  afterEach(() => vi.unstubAllGlobals())

  it('keeps each row disabled until its own save returns', async () => {
    const release = holdSaves()
    const user = userEvent.setup()
    render(<DeveloperPicker />)

    const a = await screen.findByRole('checkbox', { name: 'Developer A is a developer' })
    const b = screen.getByRole('checkbox', { name: 'Developer B is a developer' })
    await user.click(a)
    await user.click(b)
    expect(a).toBeDisabled()
    expect(b).toBeDisabled()

    release.get('dev-b@example.test')!()
    await waitFor(() => expect(b).toBeChecked())
    expect(a).toBeDisabled()

    release.get('dev-a@example.test')!()
    await waitFor(() => expect(a).toBeChecked())
    expect(a).toBeEnabled()
    expect(b).toBeEnabled()
  })
})
