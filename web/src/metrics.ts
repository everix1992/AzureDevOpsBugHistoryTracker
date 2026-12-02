import type { MethodFilter, MetricsQuery, MetricsResult, Note, PersonDto, SprintPoint, SprintRef } from './api/types'

export interface MetricsFilterValues {
  fromSprintId: number | null
  toSprintId: number | null
  /** Developer keys; empty means every developer. */
  developers: string[]
  method: MethodFilter
  includeInactive: boolean
  rolling: boolean
  /** The follow-up window as typed; empty is off. */
  followUpDays: string
}

export const DEFAULT_METRICS_FILTERS: MetricsFilterValues = {
  fromSprintId: null,
  toSprintId: null,
  developers: [],
  method: 'All',
  includeInactive: false,
  rolling: false,
  followUpDays: '',
}

export const METHOD_LABELS: Record<MethodFilter, string> = {
  All: 'All',
  AutomaticOnly: 'Automatic only',
  ReviewedOnly: 'Reviewed only',
}

/** A whole number of days, or null when the window is off or not yet a valid number. */
export function followUpWindow(text: string): number | null {
  if (!/^\d+$/.test(text.trim())) return null
  return Number(text.trim())
}

/** Defaults are left out, so the server applies its own (all methods, active developers, no window). */
export function metricsQuery(filters: MetricsFilterValues): MetricsQuery {
  return {
    fromSprintId: filters.fromSprintId ?? undefined,
    toSprintId: filters.toSprintId ?? undefined,
    developers: filters.developers.length > 0 ? filters.developers : undefined,
    filter: filters.method === 'All' ? undefined : filters.method,
    includeInactive: filters.includeInactive ? true : undefined,
    followUpDays: followUpWindow(filters.followUpDays) ?? undefined,
  }
}

/** Shares split a bug between developers, so counts can be fractional. */
export function formatCount(value: number): string {
  return Number.isInteger(value) ? String(value) : value.toFixed(1).replace(/\.0$/, '')
}

export const SERIES_SLOTS = 8
const FOLD = 'var(--series-fold)'

/**
 * A colour per developer that does not depend on the filters: the owner takes slot 1 and everyone else the next slots
 * in key order across every developer ever marked, so hiding someone never repaints the rest. Past the eighth slot
 * developers share a neutral colour.
 */
export function seriesColours(people: PersonDto[]): Map<string, string> {
  const colours = new Map<string, string>()
  const developers = people.filter((p) => p.isDeveloper)
  const me = developers.find((p) => p.isMe)
  if (me) colours.set(me.key, 'var(--series-1)')
  const others = developers.filter((p) => p !== me).sort((a, b) => a.key.localeCompare(b.key))
  others.forEach((p, i) => {
    const slot = i + 2
    colours.set(p.key, slot <= SERIES_SLOTS ? `var(--series-${slot})` : FOLD)
  })
  return colours
}

export function colourFor(colours: Map<string, string>, key: string): string {
  return colours.get(key) ?? FOLD
}

/** One sprint on the chart. `x` is the sprint's index; values are keyed by developer key. */
export interface TrendRow {
  x: number
  sprintId: number
  name: string
  provisional: boolean
  values: Record<string, number | null>
  median: number | null
}

/** A note drawn on the chart: its number in the notes panel and its position on the sprint index axis. */
export interface NoteMarker {
  note: Note
  number: number
  x: number
}

const pick = (p: SprintPoint | undefined, rolling: boolean) => (p ? (rolling ? p.rolling3 : p.bugs) : null)

export function trendRows(result: MetricsResult, rolling: boolean): TrendRow[] {
  return result.sprints.map((s, i) => ({
    x: i,
    sprintId: s.sprintId,
    name: s.name,
    provisional: s.provisional,
    values: Object.fromEntries(
      result.series.map((d) => [d.developerKey, pick(d.points.find((p) => p.sprintId === s.sprintId), rolling)]),
    ),
    median: pick(result.teamMedian.find((p) => p.sprintId === s.sprintId), rolling),
  }))
}

const dayNumber = (date: string) => Date.UTC(+date.slice(0, 4), +date.slice(5, 7) - 1, +date.slice(8, 10)) / 86_400_000

/**
 * Places each note inside the sprint its date falls in, in proportion to the day. A note dated in a gap between two
 * shown sprints sits on their boundary. Notes before the first or after the last shown sprint get no marker; they stay
 * listed in the panel.
 */
export function placeNotes(notes: Note[], sprints: SprintRef[]): NoteMarker[] {
  const placed: Omit<NoteMarker, 'number'>[] = []
  for (const note of [...notes].sort((a, b) => a.date.localeCompare(b.date) || a.id - b.id)) {
    const index = sprints.findIndex((s) => s.start <= note.date && note.date <= s.finish)
    if (index >= 0) {
      const s = sprints[index]
      const days = dayNumber(s.finish) - dayNumber(s.start) + 1
      const into = dayNumber(note.date) - dayNumber(s.start) + 0.5
      placed.push({ note, x: index - 0.5 + into / days })
      continue
    }
    const before = sprints.findIndex((s, i) => s.finish < note.date && i + 1 < sprints.length && note.date < sprints[i + 1].start)
    if (before >= 0) placed.push({ note, x: before + 0.5 })
  }
  return placed.map((m, i) => ({ ...m, number: i + 1 }))
}
