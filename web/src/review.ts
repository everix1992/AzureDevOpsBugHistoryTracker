import type { AttributionStatus, OutOfScopeReason, ReviewReason } from './api/types'

export interface Filters {
  status: AttributionStatus
  reason: ReviewReason | OutOfScopeReason | ''
  foundSprintId: number | null
  mine: boolean
}

export const DEFAULT_FILTERS: Filters = { status: 'NeedsReview', reason: '', foundSprintId: null, mine: false }

export const STATUS_LABELS: Record<AttributionStatus, string> = {
  NeedsReview: 'Needs review',
  Attributed: 'Attributed',
  NoDeveloperCause: 'No developer cause',
  OutOfScope: 'Out of scope',
}

export const REASON_LABELS: Record<string, string> = {
  NoRelatedStory: 'No related story',
  SeveralCandidates: 'Several candidates',
  NoDeveloperFound: 'No developer found',
  ReviewOutdated: 'Review outdated',
  BeforeStartDate: 'Before tracking start',
  IgnoredState: 'Ignored state',
  AreaFilter: 'Outside the tracked areas',
  ExcludedAncestor: 'Under an excluded item',
  NotADefect: 'Not a defect',
  Gone: 'Deleted in Azure DevOps',
}

/** Review candidates are grouped by source in this order. */
export const SOURCE_ORDER = ['RelatedStory', 'RelatedBug', 'SiblingStory', 'Lookup']
