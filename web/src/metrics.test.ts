import { describe, expect, it } from 'vitest'
import type { Note, SprintRef } from './api/types'
import { placeNotes } from './metrics'

// Two-week sprints with a weekend gap between them, as Azure DevOps sprints often have.
const SPRINTS: SprintRef[] = [
  { sprintId: 1, name: 'Sprint 1', start: '2026-07-01', finish: '2026-07-14', provisional: false },
  { sprintId: 2, name: 'Sprint 2', start: '2026-07-17', finish: '2026-07-30', provisional: false },
]

const note = (id: number, date: string): Note => ({ id, date, text: `Note ${id}` })

describe('placeNotes', () => {
  it('places a note inside a sprint in proportion to its day', () => {
    const [marker] = placeNotes([note(1, '2026-07-01')], SPRINTS)

    // Day 1 of 14 sits half a day in from the sprint's left edge (-0.5).
    expect(marker.x).toBeCloseTo(-0.5 + 0.5 / 14)
    expect(marker.number).toBe(1)
  })

  it('puts a note dated between two sprints on their boundary', () => {
    const markers = placeNotes([note(1, '2026-07-15'), note(2, '2026-07-16')], SPRINTS)

    expect(markers.map((m) => m.x)).toEqual([0.5, 0.5])
    expect(markers.map((m) => m.number)).toEqual([1, 2])
  })

  it('leaves out a note before the first sprint', () => {
    expect(placeNotes([note(1, '2026-06-30')], SPRINTS)).toEqual([])
  })

  it('leaves out a note after the last sprint', () => {
    expect(placeNotes([note(1, '2026-07-31')], SPRINTS)).toEqual([])
  })
})
