import type { ProductClient } from './client';
import { useProjectQuery } from './scope';
import { record, text } from './planningModel';
import { validId } from './model';

const roles = [
  'ProductOwner',
  'SolutionArchitect',
  'TechnicalLead',
  'SoftwareEngineer',
  'LeadSoftwareEngineer',
  'QaEngineer',
];
const abbreviations = ['PO', 'SA', 'TL', 'SE', 'LSE', 'QA'];
type Role = {
  role: string;
  title: string;
  goal: string;
  model: string;
  source: string;
  leases: { id: string; model: string; state: string; startedUtc: string }[];
};
export async function readTeam(
  client: ProductClient,
  id: string,
  signal: AbortSignal,
): Promise<Role[]> {
  const [rawRoster, rawModels, rawLeases] = await Promise.all([
    client.roster(signal),
    client.roleModels(id, signal),
    client.leases(id, signal),
  ]);
  const roster = record(rawRoster).agents,
    models = record(rawModels).agents,
    leases = record(rawLeases).leases;
  if (
    !Array.isArray(roster) ||
    !Array.isArray(models) ||
    !Array.isArray(leases) ||
    roster.length !== 6 ||
    models.length !== 6 ||
    leases.length > 200
  )
    throw new Error('Invalid team metadata');
  const rosterRows = roster.map(record),
    modelRows = models.map(record);
  const leaseRows = leases.map(record);
  const output = roles.map((role) => {
    const matches = rosterRows.filter((r) => r.role === role),
      configured = modelRows.filter((r) => r.role === role);
    if (matches.length !== 1 || configured.length !== 1 || matches[0].canExecuteCode !== false)
      throw new Error('Invalid roster binding');
    return {
      role,
      title: text(matches[0].title, 100),
      goal: text(matches[0].goal, 2000),
      model: text(configured[0].model, 200),
      source: text(configured[0].source, 100),
      leases: leaseRows
        .filter((l) => l.role === role)
        .map((l) => {
          if (!validId(l.id)) throw new Error('Invalid lease identity');
          return {
            id: l.id,
            model: text(l.model, 200),
            state: text(l.state, 50),
            startedUtc: text(l.startedUtc, 80),
          };
        }),
    };
  });
  if (
    new Set(leaseRows.map((l) => l.id)).size !== leaseRows.length ||
    leaseRows.some((l) => !roles.includes(String(l.role)))
  )
    throw new Error('Invalid lease scope');
  return output;
}

export function HubSpokeVisualization() {
  const spokeDetails = [
    ['SA', 'Solution Architect', 'Architecture'],
    ['TL', 'Technical Lead', 'Work planning'],
    ['SE', 'Software Engineer', 'Implementation'],
    ['LE', 'Lead Software Engineer', 'Source review'],
    ['QA', 'QA Engineer', 'Acceptance review'],
  ] as const;
  return (
    <section className="hub-spoke" aria-label="Hub and spoke coordination topology">
      <div className="hub-spoke-heading">
        <div>
          <h3>Coordination topology</h3>
          <p className="muted">Product Owner hub · all other roles are spokes</p>
        </div>
        <span className="hub-spoke-rule">No spoke-to-spoke communication</span>
      </div>
      <div className="hub-spoke-hub">
        <span className="hub-spoke-mark">PO</span>
        <span>
          <strong>Product Owner</strong>
          <small>Coordinator / hub</small>
        </span>
      </div>
      <div className="hub-spoke-connector" aria-hidden="true">
        <span />
        <span />
        <span />
        <span />
        <span />
      </div>
      <div className="hub-spoke-spokes">
        {spokeDetails.map(([mark, title, work]) => (
          <div className="hub-spoke-spoke" key={title}>
            <span className="hub-spoke-mark">{mark}</span>
            <span>
              <strong>{title}</strong>
              <small>{work} · via Product Owner</small>
            </span>
          </div>
        ))}
      </div>
    </section>
  );
}
export function TeamPanel() {
  const query = useProjectQuery('team', readTeam);
  if (!query.value)
    return (
      <div>
        <p role={query.error ? 'alert' : 'status'}>{query.error ?? 'Reading team metadata…'}</p>
        {query.error && <button onClick={query.reload}>Retry team readback</button>}
      </div>
    );
  return (
    <div>
      {query.error && (
        <p role="alert" className="error">
          {query.error} Last successful readback only.
        </p>
      )}
      <HubSpokeVisualization />
      {query.value.map((role, index) => {
        const active = role.leases.filter((l) => l.state === 'Active');
        return (
          <details className="team-role" key={role.role}>
            <summary>
              <span className="role-mark">{abbreviations[index]}</span>
              <span>
                {role.title}
                <small>{role.model}</small>
                <small>
                  {active.length
                    ? active.length + ' recorded active lease(s)'
                    : 'No active lease in bounded readback'}
                </small>
              </span>
            </summary>
            <p>{role.goal}</p>
            <p className="muted">Configured model source: {role.source}</p>
            {role.leases.slice(0, 5).map((l) => (
              <p className="muted" key={l.id}>
                {l.state} · {l.model} · {l.startedUtc}
              </p>
            ))}
          </details>
        );
      })}
      <p className="muted">
        Most recent 200 leases; not proof of complete role state or inactivity.
      </p>
    </div>
  );
}
