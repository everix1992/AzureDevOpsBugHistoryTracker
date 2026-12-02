import type { IsoDate, IsoDateTime } from './api/types'

const pad = (n: number) => String(n).padStart(2, '0')

export function todayIso(now = new Date()): IsoDate {
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`
}

/** A DateOnly the server left at its default (0001-01-01) has never been set. */
export function isSetDate(date: IsoDate | null | undefined): date is IsoDate {
  return !!date && /^\d{4}-\d{2}-\d{2}$/.test(date) && date > '0001-01-01'
}

function localDate(date: IsoDate): Date {
  const [y, m, d] = date.split('-').map(Number)
  return new Date(y, m - 1, d)
}

export function formatDate(date: IsoDate): string {
  return localDate(date).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' })
}

export function formatMonth(date: IsoDate): string {
  return localDate(date).toLocaleDateString(undefined, { month: 'short', year: 'numeric' })
}

export function formatDateTime(value: IsoDateTime): string {
  return new Date(value).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })
}

export function formatAgo(value: IsoDateTime, now = Date.now()): string {
  const minutes = Math.round((now - new Date(value).getTime()) / 60000)
  if (minutes < 1) return 'just now'
  if (minutes < 60) return `${minutes} min ago`
  const hours = Math.round(minutes / 60)
  if (hours < 48) return `${hours} h ago`
  return `${Math.round(hours / 24)} days ago`
}
