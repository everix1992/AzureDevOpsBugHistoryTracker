import {
  CartesianGrid,
  Line,
  LineChart,
  ReferenceArea,
  ReferenceLine,
  Tooltip,
  XAxis,
  YAxis,
  type TooltipContentProps,
} from 'recharts'
import type { DeveloperSeries, MetricsResult, SprintRef } from '../api/types'
import { formatDate } from '../dates'
import { colourFor, formatCount, trendRows, type NoteMarker, type TrendRow } from '../metrics'

interface Props {
  result: MetricsResult
  rolling: boolean
  markers: NoteMarker[]
  colours: Map<string, string>
  /** What the median line is a median of; null hides it (one developer has no median to compare with). */
  medianLabel: string | null
}

/** Clean ticks from 0 to just above the highest value: halves for small counts, whole numbers otherwise. */
function valueTicks(rows: TrendRow[]): number[] {
  const values = rows.flatMap((r) => [r.median, ...Object.values(r.values)]).filter((v): v is number => v !== null)
  const top = Math.max(1, Math.ceil(Math.max(0, ...values)))
  const step = top <= 2 ? 0.5 : top <= 5 ? 1 : Math.ceil(top / 4)
  const ticks: number[] = []
  for (let v = 0; v < top + step; v += step) ticks.push(v)
  return ticks
}

/** Runs of consecutive provisional sprints, as index ranges. */
function provisionalBands(sprints: SprintRef[]): [number, number][] {
  const bands: [number, number][] = []
  sprints.forEach((s, i) => {
    if (!s.provisional) return
    const last = bands.at(-1)
    if (last && last[1] === i - 1) last[1] = i
    else bands.push([i, i])
  })
  return bands
}

/**
 * Labels the owner's line at its last drawn point. Only that line is labelled: the team median often ends at the same
 * value, and stacked end labels would detach from their lines; the legend names the rest.
 */
function endLabel(rows: TrendRow[], value: (r: TrendRow) => number | null, text: string) {
  let last = -1
  rows.forEach((r, i) => {
    if (value(r) !== null) last = i
  })
  return function EndLabel(props: { index?: number; x?: number | string; y?: number | string }) {
    if (props.index !== last || props.x === undefined || props.y === undefined) return null
    return (
      <text x={Number(props.x) + 10} y={Number(props.y)} dy="0.32em" className="trend__end-label">
        {text}
      </text>
    )
  }
}

function NoteFlag({ viewBox, number }: { viewBox?: { x?: number; y?: number }; number: number }) {
  const x = viewBox?.x ?? 0
  const y = (viewBox?.y ?? 0) - 10
  return (
    <g className="trend__note-flag">
      <circle cx={x} cy={y} r={8} />
      <text x={x} y={y} dy="0.34em" textAnchor="middle">
        {number}
      </text>
    </g>
  )
}

function legendName(d: DeveloperSeries) {
  return d.isMe ? `${d.displayName} (you)` : d.displayName
}

export default function TrendChart({ result, rolling, markers, colours, medianLabel }: Props) {
  const rows = trendRows(result, rolling)
  const bands = provisionalBands(result.sprints)
  const yTicks = valueTicks(rows)
  const ordered = [...result.series].sort((a, b) => Number(a.isMe) - Number(b.isMe))
  const me = result.series.find((d) => d.isMe)

  function TrendTooltip({ active, label }: TooltipContentProps) {
    const row = active && typeof label === 'number' ? rows[label] : undefined
    if (!row) return null
    const sprint = result.sprints[row.x]
    const lines = [...result.series].sort((a, b) => Number(b.isMe) - Number(a.isMe))
    return (
      <div className="trend__tooltip">
        <p className="trend__tooltip-title">
          {sprint.name}
          <span className="muted">
            {' '}
            {formatDate(sprint.start)} to {formatDate(sprint.finish)}
          </span>
        </p>
        {sprint.provisional && <p className="trend__tooltip-note">Bugs still arriving</p>}
        <table>
          <tbody>
            {lines.map((d) => (
              <tr key={d.developerKey}>
                <td>
                  <span className="line-key" style={{ borderColor: colourFor(colours, d.developerKey) }} />
                </td>
                <td className="num">{row.values[d.developerKey] === null ? '–' : formatCount(row.values[d.developerKey] ?? 0)}</td>
                <td className={d.isMe ? 'trend__tooltip-me' : undefined}>{legendName(d)}</td>
              </tr>
            ))}
            {medianLabel && (
              <tr>
                <td>
                  <span className="line-key line-key--median" />
                </td>
                <td className="num">{row.median === null ? '–' : formatCount(row.median)}</td>
                <td>{medianLabel}</td>
              </tr>
            )}
          </tbody>
        </table>
      </div>
    )
  }

  return (
    <div className="trend">
      <div className="trend__plot">
        <LineChart
          responsive
          style={{ width: '100%', height: 340 }}
          data={rows}
          margin={{ top: 28, right: 48, bottom: 4, left: 0 }}
          accessibilityLayer
        >
          <CartesianGrid vertical={false} stroke="var(--grid)" />
          {bands.map(([from, to]) => (
            <ReferenceArea
              key={from}
              x1={from - 0.5}
              x2={to + 0.5}
              fill="var(--provisional)"
              fillOpacity={1}
              stroke="none"
              ifOverflow="hidden"
              label={{ value: 'bugs still arriving', position: 'insideTopRight', className: 'trend__band-label' }}
            />
          ))}
          <XAxis
            dataKey="x"
            type="number"
            domain={[-0.5, rows.length - 0.5]}
            ticks={rows.map((r) => r.x)}
            tickFormatter={(x: number) => rows[x]?.name ?? ''}
            interval="preserveStartEnd"
            allowDecimals={false}
            tickLine={false}
            stroke="var(--axis)"
            tick={{ fill: 'var(--muted)', fontSize: 12 }}
          />
          <YAxis
            domain={[0, yTicks.at(-1) ?? 1]}
            ticks={yTicks}
            tickFormatter={(v: number) => formatCount(v)}
            width={36}
            tickLine={false}
            axisLine={false}
            tick={{ fill: 'var(--muted)', fontSize: 12 }}
          />
          {markers.map((m) => (
            <ReferenceLine
              key={m.note.id}
              x={m.x}
              stroke="var(--note)"
              strokeWidth={1}
              ifOverflow="hidden"
              label={<NoteFlag number={m.number} />}
            />
          ))}
          <Tooltip
            content={TrendTooltip}
            cursor={{ stroke: 'var(--rule-strong)', strokeWidth: 1 }}
            isAnimationActive={false}
          />
          {ordered.map((d) => (
            <Line
              key={d.developerKey}
              name={legendName(d)}
              type="linear"
              dataKey={(r: TrendRow) => r.values[d.developerKey]}
              stroke={colourFor(colours, d.developerKey)}
              strokeWidth={d.isMe ? 3.5 : 1.75}
              strokeOpacity={d.isMe || !me ? 1 : 0.8}
              dot={d.isMe ? { r: 4, strokeWidth: 2, stroke: 'var(--surface)', fill: colourFor(colours, d.developerKey) } : false}
              activeDot={{ r: 5, strokeWidth: 2, stroke: 'var(--surface)' }}
              label={d.isMe ? endLabel(rows, (r) => r.values[d.developerKey], 'You') : undefined}
              connectNulls={false}
              isAnimationActive={false}
            />
          ))}
          {medianLabel && (
            <Line
              name={medianLabel}
              type="linear"
              dataKey={(r: TrendRow) => r.median}
              stroke="var(--median)"
              strokeWidth={2}
              strokeDasharray="6 4"
              dot={false}
              activeDot={{ r: 4, strokeWidth: 2, stroke: 'var(--surface)', fill: 'var(--median)' }}
              connectNulls={false}
              isAnimationActive={false}
            />
          )}
        </LineChart>
      </div>

      <ul className="trend__legend" aria-label="Legend">
        {[...result.series]
          .sort((a, b) => Number(b.isMe) - Number(a.isMe))
          .map((d) => (
            <li key={d.developerKey} className={d.isMe ? 'is-me' : undefined}>
              <span
                className={`line-key${d.isMe ? ' line-key--me' : ''}`}
                style={{ borderColor: colourFor(colours, d.developerKey) }}
              />
              {legendName(d)}
            </li>
          ))}
        {medianLabel && (
          <li>
            <span className="line-key line-key--median" />
            {medianLabel}
          </li>
        )}
        {bands.length > 0 && (
          <li>
            <span className="band-key" />
            Shaded: bugs still arriving
          </li>
        )}
        {markers.length > 0 && (
          <li>
            <span className="note-key">1</span>
            Note
          </li>
        )}
      </ul>

      <details className="trend__numbers">
        <summary>Show the numbers</summary>
        <div className="scroll-table">
          <table className="table">
            <thead>
              <tr>
                <th scope="col">Sprint</th>
                {result.series.map((d) => (
                  <th key={d.developerKey} scope="col" className="num">
                    {legendName(d)}
                  </th>
                ))}
                {medianLabel && (
                  <th scope="col" className="num">
                    {medianLabel}
                  </th>
                )}
              </tr>
            </thead>
            <tbody>
              {rows.map((r) => (
                <tr key={r.sprintId}>
                  <th scope="row">
                    {r.name}
                    {r.provisional && <span className="tag">still arriving</span>}
                  </th>
                  {result.series.map((d) => (
                    <td key={d.developerKey} className="num">
                      {r.values[d.developerKey] === null ? '–' : formatCount(r.values[d.developerKey] ?? 0)}
                    </td>
                  ))}
                  {medianLabel && <td className="num">{r.median === null ? '–' : formatCount(r.median)}</td>}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </details>
    </div>
  )
}
