/** The shape every page's centre canvas is drawn from.
 *
 * One vocabulary for all of them, so a node means the same thing on Engineering as it
 * does on Quality & Delivery, and so the canvas itself never has to know which page it is
 * serving. Each page turns its own saved readback into these columns and edges; nothing
 * here reads anything or infers anything on its own. */

/** The states a node may be in. Every one is also given a word and a glyph on screen, so
 * colour is never the only signal. UNAVAILABLE means the readback could not be read —
 * never that the work is idle. */
export type FlowState =
  'ACTIVE' | 'COMPLETE' | 'WAITING' | 'BLOCKED' | 'NOT STARTED' | 'UNAVAILABLE';

export type FlowKind =
  | 'role'
  | 'run'
  | 'task'
  | 'artifact'
  | 'review'
  | 'finding'
  | 'decision'
  | 'repair'
  | 'recheck'
  | 'evidence'
  | 'assignment'
  | 'message'
  | 'event'
  | 'job';

/** One line of saved fact about a selected object.
 *
 * Identifiers, states, hashes, counts, model names and timestamps only. Never a prompt,
 * a model response, a finding's wording, a file's contents or anything else the host
 * wrote in prose: those stay on the page that owns them, behind their own controls. */
export interface FlowFact {
  label: string;
  value: string;
}

export interface FlowNode {
  id: string;
  title: string;
  kind: FlowKind;
  state: FlowState;
  /** One short line of saved fact. Never a sentence the host did not record. */
  detail?: string;
  /** A hash, identifier or model name, shown small. */
  meta?: string;
  /** What the inspector says about this object when it is selected. Derived by the page
   * from the readback it already holds, so selecting a node reads nothing further. */
  facts?: readonly FlowFact[];
}
export interface FlowColumn {
  id: string;
  title: string;
  nodes: FlowNode[];
}
export interface FlowEdge {
  from: string;
  to: string;
  /** Drawn solid and lit. An edge is live only where saved state records it happening. */
  live?: boolean;
  /** Drawn dashed, pointing back: work returning to where it was assigned from. */
  back?: boolean;
  label?: string;
}
export interface Flow {
  columns: FlowColumn[];
  edges: FlowEdge[];
  /** Said plainly when there is nothing to draw. A quiet system must look quiet. */
  empty: string | null;
}

export const emptyFlow = (empty: string): Flow => ({ columns: [], edges: [], empty });

/** A glyph per state, so the state is readable without colour. */
export const flowGlyph: Record<FlowState, string> = {
  ACTIVE: '▶',
  COMPLETE: '✓',
  WAITING: '⏸',
  BLOCKED: '✕',
  'NOT STARTED': '○',
  UNAVAILABLE: '?',
};

/** Only nodes in this state draw a lit edge. */
export const flowEngaged = (state: FlowState): boolean => state === 'ACTIVE' || state === 'BLOCKED';

/** Every edge must name two nodes the flow actually holds. A page that derives an edge to
 * a node it did not create has a bug, and drawing it would invent a relationship. */
export function flowConsistent(flow: Flow): boolean {
  const ids = new Set(flow.columns.flatMap((column) => column.nodes.map((node) => node.id)));
  return flow.edges.every((edge) => ids.has(edge.from) && ids.has(edge.to));
}

/** Drops any edge whose ends are not both present, so a partial readback draws fewer
 * edges rather than a wrong one. */
export function prune(flow: Flow): Flow {
  const ids = new Set(flow.columns.flatMap((column) => column.nodes.map((node) => node.id)));
  return { ...flow, edges: flow.edges.filter((e) => ids.has(e.from) && ids.has(e.to)) };
}

/** The common mapping from a saved task or job state to what the canvas shows. Unknown
 * states are reported as unavailable rather than guessed into a familiar one. */
export function taskState(state: string): FlowState {
  if (state === 'Completed') return 'COMPLETE';
  if (state === 'Running') return 'ACTIVE';
  if (state === 'Pending') return 'NOT STARTED';
  if (state === 'Failed' || state === 'Interrupted') return 'BLOCKED';
  return 'UNAVAILABLE';
}
