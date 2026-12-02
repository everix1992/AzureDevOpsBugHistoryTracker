// Mirrors the JSON the BugTracker.App API sends: camelCase properties, enums as their C# names
// (JsonStringEnumConverter), DateOnly as "yyyy-MM-dd", DateTime as ISO 8601 UTC. Dictionary keys are not renamed.

/** "yyyy-MM-dd" */
export type IsoDate = string
/** ISO 8601 UTC timestamp. */
export type IsoDateTime = string

// BugTracker.Core.Model

export type StateCategory = 'New' | 'InDevelopment' | 'Resolved' | 'Closed' | 'Ignored' | 'OnHold'
export type AttributionStatus = 'Attributed' | 'NeedsReview' | 'NoDeveloperCause' | 'OutOfScope'
export type AttributionMethod = 'Rule' | 'Review'
export type ReviewReason = 'NoRelatedStory' | 'SeveralCandidates' | 'NoDeveloperFound' | 'ReviewOutdated'
export type OutOfScopeReason =
  | 'BeforeStartDate'
  | 'IgnoredState'
  | 'AreaFilter'
  | 'ExcludedAncestor'
  | 'NotADefect'
  | 'Gone'
export type ReviewOutcome = 'Attribute' | 'NoDeveloperCause' | 'Defer'
export type ScanKind = 'Regular' | 'Backfill'
export type ScanResult = 'Succeeded' | 'Failed' | 'AuthFailed' | 'Cancelled'

export interface ScanRun {
  id: number
  kind: ScanKind
  startedUtc: IsoDateTime
  finishedUtc: IsoDateTime | null
  result: ScanResult
  itemsFetched: number
  revisionsFetched: number
  error: string | null
  detail: string | null
}

export interface ReviewChoice {
  itemId: number
  developerKey: string | null
}

export interface Sprint {
  iterationId: number
  path: string
  name: string
  start: IsoDate
  finish: IsoDate
}

export interface Note {
  id: number
  date: IsoDate
  text: string
}

// BugTracker.Core.Settings

export interface TrackerSettings {
  projectUrl: string
  trackingStartDate: IsoDate
  bugTypes: string[]
  storyTypes: string[]
  /** Work item type -> state name -> category. A state with no entry is unmapped. */
  states: Record<string, Record<string, StateCategory>>
  iterationRootPath: string
  includedAreaPaths: string[]
  excludedAreaPaths: string[]
  excludedAncestorIds: number[]
  notADefectReasons: string[]
  requireCreatedBeforeBug: boolean
  preferSameParent: boolean
  provisionalSprintCount: number
  estimateField: string
  scanIntervalMinutes: number
  maxRequestsPerMinute: number
  port: number
  startWithWindows: boolean
}

// BugTracker.Core.Engine

export interface CandidateFact {
  itemId: number
  type: string
  title: string
  state: string
  /** RelatedStory, RelatedBug, SiblingStory or Lookup. */
  source: string
  sameParentAsBug: boolean
  createdBeforeBug: boolean
  daysFromDevFinishToBug: number | null
  developerKeys: string[]
  sprintIterationId: number | null
}

// BugTracker.Core.Metrics

export type MethodFilter = 'All' | 'AutomaticOnly' | 'ReviewedOnly'

export interface LagStats {
  bugs: number
  medianDays: number | null
  p80Days: number | null
  unknownLagBugs: number
}

export interface SprintRef {
  sprintId: number
  name: string
  start: IsoDate
  finish: IsoDate
  provisional: boolean
}

export interface SprintPoint {
  sprintId: number
  bugs: number
  rolling3: number | null
}

export interface DeveloperSeries {
  developerKey: string
  displayName: string
  isMe: boolean
  points: SprintPoint[]
}

export interface ComparisonRow {
  developerKey: string
  displayName: string
  isMe: boolean
  bugs: number
  /** The part of bugs that came from review. */
  reviewedBugs: number
  beforeTracking: number
}

export interface CoverageRow {
  sprintId: number
  attributed: number
  awaitingReview: number
  noDeveloperCause: number
  outOfScope: number
}

export interface MetricsResult {
  sprints: SprintRef[]
  series: DeveloperSeries[]
  teamMedian: SprintPoint[]
  comparison: ComparisonRow[]
  medianBugs: number
  coverage: CoverageRow[]
  noSprintBugs: number
  awaitingReview: number
  lag: LagStats
  sprintsHiddenAsTooYoung: number
}

// BugTracker.App.Api (Dtos.cs, NotesEndpoints.cs)

export interface BackfillDto {
  pending: boolean
  nextMonth: IsoDate | null
  until: IsoDate | null
  cancelled: boolean
}

export interface UnmappedStateDto {
  type: string
  state: string
}

export interface StatusDto {
  configured: boolean
  hasPat: boolean
  scanning: boolean
  lastScan: ScanRun | null
  backfill: BackfillDto
  unmappedStates: UnmappedStateDto[]
  demo: boolean
}

export interface SettingsDto {
  settings: TrackerSettings
  hasPat: boolean
}

export interface SavedSettingsDto {
  settings: TrackerSettings
  hasPat: boolean
  backfillSuggested: boolean
}

export interface SettingsRequest {
  settings: TrackerSettings
  /** Omit or leave empty to keep the stored token. */
  pat?: string | null
  resetData?: boolean | null
}

export interface ConnectionTestRequest {
  projectUrl: string
  /** Omit or leave empty to test with the stored token. */
  pat?: string | null
}

export type ConnectionKind = 'Ok' | 'Auth' | 'BadUrl' | 'Other'

export interface ConnectionTestDto {
  ok: boolean
  kind: ConnectionKind
  error: string | null
}

export interface StateDto {
  name: string
  historicalOnly: boolean
}

export interface TypeStatesDto {
  type: string
  states: StateDto[]
}

export interface PersonDto {
  key: string
  displayName: string
  isDeveloper: boolean
  isActive: boolean
  isMe: boolean
  seenInDevelopment: boolean
}

/** All three flags are always sent; the server sets exactly these values. */
export interface PersonUpdateRequest {
  isDeveloper: boolean
  isActive: boolean
  isMe: boolean
}

export interface ShareDto {
  causeItemId: number
  causeTitle: string
  developerKey: string
  developerName: string
  sprintName: string | null
  weight: number
}

export interface ReviewRow {
  bugId: number
  title: string
  state: string
  createdUtc: IsoDateTime
  parentId: number | null
  parentTitle: string | null
  /** An AttributionStatus name, or "SpotCheck" for a blind row. */
  status: AttributionStatus | 'SpotCheck'
  /** A ReviewReason or OutOfScopeReason name. */
  reason: ReviewReason | OutOfScopeReason | null
  method: AttributionMethod | null
  rule: string | null
  deferred: boolean
  foundSprintName: string | null
  shares: ShareDto[]
  url: string
}

export interface CandidateDto {
  fact: CandidateFact
  developerNames: string[]
  sprintName: string | null
}

export interface ReviewDecisionDto {
  outcome: ReviewOutcome
  choices: ReviewChoice[]
  decidedUtc: IsoDateTime
}

export interface BlindCandidateDto {
  itemId: number
  type: string
  title: string
  state: string
  developerKeys: string[]
  developerNames: string[]
  sprintName: string | null
  daysFromDevFinishToBug: number | null
}

export interface BlindReviewDetailDto {
  bug: ReviewRow
  candidates: BlindCandidateDto[]
  decision: ReviewDecisionDto | null
}

export interface ReviewListDto {
  total: number
  items: ReviewRow[]
}

export interface ReviewDetailDto {
  bug: ReviewRow
  candidates: CandidateDto[]
  decision: ReviewDecisionDto | null
}

export interface ReviewRequest {
  outcome: ReviewOutcome
  choices?: ReviewChoice[] | null
  shownItemIds?: number[] | null
  spotCheck?: boolean | null
}

export interface LookupRequest {
  workItemId: number
}

export interface SpotCheckStatDto {
  rule: string
  checked: number
  agreed: number
}

export interface ReviewExportEntry {
  bugId: number
  decidedUtc: IsoDateTime
  outcome: ReviewOutcome
  choices: ReviewChoice[]
  candidates: CandidateFact[]
  spotCheckRule: string | null
  spotCheckPickItemId: number | null
}

export interface NoteRequest {
  date: IsoDate
  text: string
}

// Query parameters

export interface ReviewListQuery {
  status?: AttributionStatus
  reason?: ReviewReason | OutOfScopeReason
  foundSprintId?: number
  mine?: boolean
  skip?: number
  take?: number
}

export interface MetricsQuery {
  fromSprintId?: number
  toSprintId?: number
  developers?: string[]
  filter?: MethodFilter
  includeInactive?: boolean
  followUpDays?: number
}
