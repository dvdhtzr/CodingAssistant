import { useRoleReadings } from './DiagnosticConsole';
import { roleDisplayName, stationEngaged, type StationReading } from './diagnosticsModel';
import { floorRoles, hubRole, type FloorRole } from './floorModel';
import { useFloor } from './FloorWorkspace';
import type { ActivityState } from './activity';
import type { JourneyState } from './journeyModel';

/** Where each role sits on the canvas, in the SVG's own coordinates. The hub is at the
 * centre and every spoke hangs off it, so the geometry itself cannot express a
 * spoke-to-spoke route: there is no pair of spoke anchors to draw between. */
const canvas = { width: 1000, height: 560 };
const hubAnchor = { x: 500, y: 280, halfWidth: 150, halfHeight: 56 };
const spokeAnchors: Record<Exclude<FloorRole, typeof hubRole>, { x: number; y: number }> = {
  SolutionArchitect: { x: 170, y: 86 },
  TechnicalLead: { x: 170, y: 280 },
  SoftwareEngineer: { x: 170, y: 474 },
  LeadSoftwareEngineer: { x: 830, y: 183 },
  QaEngineer: { x: 830, y: 377 },
};
const spokeHalfWidth = 140;

/** One hub-to-spoke assignment edge and its return edge, drawn only where saved state
 * records real coordination. A quiet system draws no edge at all. */
function edge(role: Exclude<FloorRole, typeof hubRole>) {
  const spoke = spokeAnchors[role];
  const left = spoke.x < hubAnchor.x;
  const from = {
    x: hubAnchor.x + (left ? -hubAnchor.halfWidth : hubAnchor.halfWidth),
    y: hubAnchor.y,
  };
  const to = { x: spoke.x + (left ? spokeHalfWidth : -spokeHalfWidth), y: spoke.y };
  const midX = (from.x + to.x) / 2;
  return {
    out: `M ${from.x} ${from.y - 7} C ${midX} ${from.y - 7}, ${midX} ${to.y - 7}, ${to.x} ${to.y - 7}`,
    back: `M ${to.x} ${to.y + 7} C ${midX} ${to.y + 7}, ${midX} ${from.y + 7}, ${from.x} ${from.y + 7}`,
  };
}

/** The Overview topology: who holds authority now, what is assigned, and where the work
 * returns. Every node and every edge is a projection of saved readback. Nothing here
 * dispatches work, and nothing animates unless the saved state actually changed. */
export function TopologyCanvas({
  activity,
  journey,
}: {
  activity: ActivityState;
  journey: JourneyState;
}) {
  const { readings, model, readable } = useRoleReadings(activity, journey);
  const { select, selection } = useFloor();
  const spokes = floorRoles.filter((r): r is Exclude<FloorRole, typeof hubRole> => r !== hubRole);
  const engaged = spokes.filter((role) => stationEngaged(readings.get(role)!));

  const node = (role: FloorRole, position: { x: number; y: number }, kind: 'hub' | 'spoke') => {
    const reading = readings.get(role)!;
    const pressed = selection?.kind === 'role' && selection.role === role;
    return (
      <button
        key={role}
        className={'dx-node dx-node-' + kind}
        data-state={reading.state}
        data-engaged={stationEngaged(reading)}
        aria-pressed={pressed}
        style={{
          left: (position.x / canvas.width) * 100 + '%',
          top: (position.y / canvas.height) * 100 + '%',
        }}
        onClick={() => select({ kind: 'role', role })}
      >
        <span className="dx-node-head">
          <span className="dx-node-role">{roleDisplayName[role]}</span>
          <span className="dx-node-kind">{kind === 'hub' ? 'HUB' : 'SPOKE'}</span>
        </span>
        <span className="dx-node-state">
          {/* The glyph repeats the state, so colour is never the only signal. */}
          <span aria-hidden="true" className="dx-node-glyph">
            {glyph[reading.state]}
          </span>
          {reading.state}
        </span>
        <small className="dx-node-detail">{reading.detail}</small>
        <small className="dx-node-model">{model(role)}</small>
      </button>
    );
  };

  return (
    <section className="dx-map" aria-label="Command map">
      <div className="dx-map-head">
        <div>
          <h2>Command map</h2>
          <p className="muted">
            Every assignment and message goes through the Product Owner. The roles never talk to
            each other directly.
          </p>
        </div>
        <p className="dx-map-state" role="status">
          {!readable
            ? 'Readback unavailable'
            : engaged.length === 0
              ? 'No active coordination'
              : engaged.length + (engaged.length === 1 ? ' role engaged' : ' roles engaged')}
        </p>
      </div>
      <div
        className="dx-topology"
        data-readable={readable}
        role="group"
        aria-label="Hub and spoke coordination topology"
      >
        {/* The edges carry no information the nodes and the summary below do not also
            state in words, so assistive technology is pointed at those instead. */}
        <svg
          className="dx-edges"
          viewBox={`0 0 ${canvas.width} ${canvas.height}`}
          preserveAspectRatio="none"
          aria-hidden="true"
          focusable="false"
        >
          <defs>
            <marker
              id="dx-arrow-out"
              viewBox="0 0 10 10"
              refX="9"
              refY="5"
              markerWidth="6"
              markerHeight="6"
              orient="auto-start-reverse"
            >
              <path d="M 0 0 L 10 5 L 0 10 z" className="dx-arrow-out" />
            </marker>
            <marker
              id="dx-arrow-back"
              viewBox="0 0 10 10"
              refX="9"
              refY="5"
              markerWidth="6"
              markerHeight="6"
              orient="auto-start-reverse"
            >
              <path d="M 0 0 L 10 5 L 0 10 z" className="dx-arrow-back" />
            </marker>
          </defs>
          {spokes.map((role) => {
            const reading = readings.get(role)!;
            const paths = edge(role);
            const live = stationEngaged(reading);
            return (
              <g key={role} data-role={role} data-state={reading.state} data-live={live}>
                <path
                  className="dx-edge dx-edge-out"
                  d={paths.out}
                  markerEnd="url(#dx-arrow-out)"
                />
                <path
                  className="dx-edge dx-edge-back"
                  d={paths.back}
                  markerEnd="url(#dx-arrow-back)"
                />
              </g>
            );
          })}
        </svg>
        {node(hubRole, hubAnchor, 'hub')}
        {spokes.map((role) => node(role, spokeAnchors[role], 'spoke'))}
      </div>
      <TopologySummary readings={readings} readable={readable} journey={journey} />
    </section>
  );
}

/** The topology in words: the same facts the canvas draws, for a screen reader, for a
 * narrow window, and for an owner who would rather read than look. */
function TopologySummary({
  readings,
  readable,
  journey,
}: {
  readings: ReadonlyMap<FloorRole, StationReading>;
  readable: boolean;
  journey: JourneyState;
}) {
  const engaged = floorRoles.filter(
    (role) => role !== hubRole && stationEngaged(readings.get(role)!),
  );
  return (
    <div className="dx-map-foot">
      <h3 className="dx-sr-only">Coordination links</h3>
      {!readable ? (
        <p className="muted">
          Readback unavailable. No link is drawn, because no current state could be read.
        </p>
      ) : engaged.length === 0 ? (
        <p className="muted">
          No active coordination. No assignment is recorded for any role right now.
        </p>
      ) : (
        <ul className="dx-link-list">
          {engaged.map((role) => (
            <li key={role}>
              Product Owner → {roleDisplayName[role]}: {readings.get(role)!.state} ·{' '}
              {readings.get(role)!.detail} · returns to Product Owner
            </li>
          ))}
        </ul>
      )}
      <p className="muted">
        Select a role to inspect its saved evidence. Selecting nothing dispatches nothing.
        {journey.role && readable ? ' Current authority: ' + journey.role + '.' : ''}
      </p>
    </div>
  );
}

/** A non-colour signal for every state the readback can report. */
const glyph: Record<StationReading['state'], string> = {
  ACTIVE: '▶',
  REVIEWING: '◉',
  WAITING: '⏸',
  COMPLETE: '✓',
  BLOCKED: '✕',
  'NOT STARTED': '○',
  UNAVAILABLE: '?',
};
