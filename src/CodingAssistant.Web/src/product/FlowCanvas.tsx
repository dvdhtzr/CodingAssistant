import { useMemo } from 'react';
import { flowGlyph, prune, type Flow, type FlowNode } from './flowModel.ts';

/** The console canvas the page centres share.
 *
 * It draws the columns and edges a page derived from its own saved readback and does no
 * reading of its own, so it can neither invent a node nor keep one alive after the state
 * behind it is gone. Nodes are real buttons: the keyboard reaches every one, and
 * selecting one is what tells the inspector at the right what to describe.
 *
 * The layout is computed, so node positions are inline: a stylesheet cannot know how many
 * tasks a run has. No colour is set inline; every colour comes from the stylesheet. */
export function FlowCanvas({
  flow: raw,
  label,
  selectedId,
  onSelect,
  footer,
}: {
  flow: Flow;
  label: string;
  selectedId?: string | null;
  onSelect?: (node: FlowNode) => void;
  footer?: string;
}) {
  const flow = useMemo(() => prune(raw), [raw]);
  const columns = flow.columns.filter((column) => column.nodes.length > 0);

  if (!columns.length)
    return (
      <div className="dx-flow-empty" role="group" aria-label={label}>
        <p className="muted">{flow.empty ?? 'Nothing recorded yet.'}</p>
      </div>
    );

  const tallest = Math.max(...columns.map((column) => column.nodes.length));
  const place = (columnIndex: number, nodeIndex: number, nodes: number) => ({
    x: ((columnIndex + 0.5) / columns.length) * 100,
    y: ((nodeIndex + 0.5) / nodes) * 100,
  });
  const at = new Map<string, { x: number; y: number }>();
  columns.forEach((column, columnIndex) =>
    column.nodes.forEach((node, nodeIndex) =>
      at.set(node.id, place(columnIndex, nodeIndex, column.nodes.length)),
    ),
  );
  // Half the width of a node, as a percentage of the canvas, so an edge can stop at the
  // edge of a node instead of running underneath it.
  const half = 100 / columns.length / 2 - 1.5;

  return (
    <div
      className="dx-flow"
      role="group"
      aria-label={label}
      style={{ height: Math.max(150, tallest * 92 + 40) }}
    >
      <svg
        className="dx-flow-edges"
        viewBox="0 0 100 100"
        preserveAspectRatio="none"
        aria-hidden="true"
        focusable="false"
      >
        <defs>
          <marker
            id="dx-flow-arrow"
            viewBox="0 0 10 10"
            refX="9"
            refY="5"
            markerWidth="5"
            markerHeight="5"
            orient="auto-start-reverse"
          >
            <path d="M 0 0 L 10 5 L 0 10 z" className="dx-flow-head" />
          </marker>
        </defs>
        {flow.edges.map((edge, index) => {
          const from = at.get(edge.from)!;
          const to = at.get(edge.to)!;
          const forward = from.x <= to.x;
          const start = {
            x: from.x + (forward ? half : -half),
            y: from.y + (edge.back ? 1.5 : -1.5),
          };
          const end = { x: to.x + (forward ? -half : half), y: to.y + (edge.back ? 1.5 : -1.5) };
          const midX = (start.x + end.x) / 2;
          return (
            <path
              key={edge.from + '>' + edge.to + '#' + index}
              className={'dx-flow-edge' + (edge.back ? ' dx-flow-edge-back' : '')}
              data-live={!!edge.live}
              d={`M ${start.x} ${start.y} C ${midX} ${start.y}, ${midX} ${end.y}, ${end.x} ${end.y}`}
              markerEnd="url(#dx-flow-arrow)"
            />
          );
        })}
      </svg>
      {/* h3, under the page's own h2: a reader listing the headings should not meet a level
          that skips one. The size is the stylesheet's business, not the level's. */}
      {columns.map((column, columnIndex) => (
        <h3
          key={'head-' + column.id}
          className="dx-flow-column-title"
          style={{ left: place(columnIndex, 0, 1).x + '%' }}
        >
          {column.title}
        </h3>
      ))}
      {columns.map((column, columnIndex) =>
        column.nodes.map((node, nodeIndex) => {
          const position = place(columnIndex, nodeIndex, column.nodes.length);
          const content = (
            <>
              <span className="dx-flow-node-head">
                <span className="dx-flow-node-title">{node.title}</span>
                <span className="dx-flow-node-kind">{node.kind}</span>
              </span>
              <span className="dx-flow-node-state">
                <span aria-hidden="true">{flowGlyph[node.state]}</span>
                {node.state}
              </span>
              {node.detail && <small className="dx-flow-node-detail">{node.detail}</small>}
              {node.meta && <small className="dx-flow-node-meta">{node.meta}</small>}
            </>
          );
          const style = {
            left: position.x + '%',
            top: position.y + '%',
            width: 100 / columns.length - 3 + '%',
          };
          if (!onSelect)
            return (
              <div
                key={node.id}
                className="dx-flow-node"
                data-kind={node.kind}
                data-state={node.state}
                style={style}
              >
                {content}
              </div>
            );
          return (
            <button
              key={node.id}
              className="dx-flow-node"
              data-kind={node.kind}
              data-state={node.state}
              aria-pressed={selectedId === node.id}
              style={style}
              onClick={() => onSelect(node)}
            >
              {content}
            </button>
          );
        }),
      )}
      {footer && <p className="dx-flow-foot muted">{footer}</p>}
    </div>
  );
}

/** The same flow in words: what a screen reader is given, and what a narrow window shows
 * in place of the diagram. Nothing here is additional to the canvas; it is the canvas. */
export function FlowSummary({ flow: raw, label }: { flow: Flow; label: string }) {
  const flow = prune(raw);
  const byId = new Map(
    flow.columns.flatMap((column) => column.nodes.map((node) => [node.id, node] as const)),
  );
  if (!flow.columns.some((column) => column.nodes.length)) return null;
  return (
    <div className="dx-flow-summary">
      <h3 className="dx-sr-only">{label} in words</h3>
      <ul className="dx-link-list">
        {flow.columns.map((column) => (
          <li key={column.id}>
            <b>{column.title}:</b>{' '}
            {column.nodes
              .map(
                (node) =>
                  node.title + ' — ' + node.state + (node.detail ? ' · ' + node.detail : ''),
              )
              .join('; ') || 'nothing recorded'}
          </li>
        ))}
        {flow.edges.map((edge, index) => (
          <li key={'e' + index}>
            {byId.get(edge.from)?.title} {edge.back ? 'returns to' : '→'} {byId.get(edge.to)?.title}
            {edge.label ? ' · ' + edge.label : ''}
          </li>
        ))}
      </ul>
    </div>
  );
}
