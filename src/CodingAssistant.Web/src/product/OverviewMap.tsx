import { HubSpokeVisualization } from './TeamPanel';
import { useRoleReadings } from './DiagnosticConsole';
import { stationEngaged } from './diagnosticsModel';
import type { FloorRole } from './floorModel';
import { useFloor } from './FloorWorkspace';
import type { ActivityState } from './activity';
import type { JourneyState } from './journeyModel';

const tones: Record<FloorRole, string> = {
  ProductOwner: 'violet',
  SolutionArchitect: 'blue',
  TechnicalLead: 'amber',
  SoftwareEngineer: 'mint',
  LeadSoftwareEngineer: 'indigo',
  QaEngineer: 'rose',
};

/** The Overview command map: who holds authority now, from saved readback only.
 * Every message goes through the Product Owner, so the tree draws no spoke-to-spoke
 * edge and a quiet system draws no highlight at all. */
export function OverviewMap({
  activity,
  journey,
}: {
  activity: ActivityState;
  journey: JourneyState;
}) {
  const { readings, model, readable } = useRoleReadings(activity, journey);
  const { select, selection } = useFloor();
  const engagedCount = [...readings.values()].filter(stationEngaged).length;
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
            : engagedCount === 0
              ? 'Nothing is running'
              : engagedCount + (engagedCount === 1 ? ' role engaged' : ' roles engaged')}
        </p>
      </div>
      <HubSpokeVisualization
        station={(role) => {
          const key = role as FloorRole;
          const reading = readings.get(key)!;
          return {
            tone: tones[key],
            stateTone: reading.state,
            active: reading.state === 'ACTIVE' || reading.state === 'REVIEWING',
            engaged: stationEngaged(reading),
            pressed: selection?.kind === 'role' && selection.role === key,
            onSelect: () => select({ kind: 'role', role: key }),
            model: model(key),
            state: reading.state,
            assignment: reading.detail,
          };
        }}
      />
      <p className="muted dx-map-foot">
        Select a role to inspect its saved evidence. Selecting nothing dispatches nothing.
        {journey.role && readable ? ' Current authority: ' + journey.role + '.' : ''}
      </p>
    </section>
  );
}
