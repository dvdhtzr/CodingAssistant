import type { ReactNode } from 'react';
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

/** One workstation in the topology. The Engineering Floor supplies saved evidence and selection;
 * the Team panel renders the same tree without either. */
export type Station = {
  tone?: string;
  active?: boolean;
  pressed?: boolean;
  model?: ReactNode;
  state?: ReactNode;
  assignment?: ReactNode;
  onSelect?: () => void;
  /** A derived role state such as ACTIVE or BLOCKED, for high-contrast styling. */
  stateTone?: string;
  /** Drawn on the connector only for a real assignment or active coordination. */
  engaged?: boolean;
};
const topology = [
  ['ProductOwner', 'PO', 'Product Owner', 'Asks you what to build and coordinates'],
  ['SolutionArchitect', 'SA', 'Solution Architect', 'Recommends how to build it'],
  ['TechnicalLead', 'TL', 'Technical Lead', 'Writes the plan and gives advice'],
  ['SoftwareEngineer', 'SE', 'Software Engineer', 'Writes and repairs the code'],
  ['LeadSoftwareEngineer', 'LE', 'Lead Software Engineer', 'Reviews the code'],
  ['QaEngineer', 'QA', 'QA Engineer', 'Checks it against the requirements'],
] as const;
export function HubSpokeVisualization({ station }: { station?: (role: string) => Station }) {
  function node([role, mark, title, work]: (typeof topology)[number], className: string) {
    const detail = station?.(role);
    const body = (
      <>
        <span className="hub-spoke-top">
          <span className="hub-spoke-mark">{mark}</span>
          <span className="hub-spoke-name">
            <strong>{title}</strong>
            <small>{work}</small>
          </span>
        </span>
        {detail?.model !== undefined && <small className="hub-spoke-model">{detail.model}</small>}
        {detail?.state !== undefined && <span className="ef-agent-state">{detail.state}</span>}
        {detail?.assignment !== undefined && (
          <span className="ef-assignment">{detail.assignment}</span>
        )}
      </>
    );
    if (!detail?.onSelect)
      return (
        <div className={className} key={role}>
          {body}
        </div>
      );
    return (
      <button
        className={className + ' ef-station'}
        key={role}
        data-tone={detail.tone}
        data-active={!!detail.active}
        data-state={detail.stateTone}
        aria-pressed={!!detail.pressed}
        onClick={detail.onSelect}
      >
        {body}
      </button>
    );
  }
  return (
    <section className="hub-spoke" aria-label="Hub and spoke coordination topology">
      {/* The floor has its own heading, and its tree already shows who reports to whom. */}
      {!station && (
        <div className="hub-spoke-heading">
          <div>
            <h3>Who does what</h3>
            <p className="muted">Everyone reports to the Product Owner</p>
          </div>
          <span className="hub-spoke-rule">They never talk to each other directly</span>
        </div>
      )}
      {node(topology[0], 'hub-spoke-hub')}
      <div className="hub-spoke-connector" aria-hidden="true">
        <span className="hub-spoke-trunk" />
        <div className="hub-spoke-branches">
          <span className="hub-spoke-bar" />
          {topology.slice(1).map(([role]) => (
            <span key={role} data-engaged={!!station?.(role).engaged} />
          ))}
        </div>
      </div>
      <div className="hub-spoke-spokes">
        {topology.slice(1).map((entry) => node(entry, 'hub-spoke-spoke'))}
      </div>
    </section>
  );
}
export function TeamPanel() {
  const query = useProjectQuery('team', readTeam);
  if (!query.value)
    return (
      <div>
        <p role={query.error ? 'alert' : 'status'}>{query.error ?? 'Reading the team…'}</p>
        {query.error && <button onClick={query.reload}>Try again</button>}
      </div>
    );
  return (
    <div>
      {query.error && (
        <p role="alert" className="error">
          {query.error} This is what was read last.
        </p>
      )}
      <HubSpokeVisualization />
      <details className="quality-fold team-models">
        <summary>
          Models and latest work{' '}
          <small>
            {query.value.filter((r) => r.leases.some((l) => l.state === 'Active')).length} working
            now
          </small>
        </summary>
        {query.value.map((role, index) => {
          const active = role.leases.filter((l) => l.state === 'Active');
          return (
            <details className="team-role" key={role.role}>
              <summary>
                <span className="role-mark">{abbreviations[index]}</span>
                <span>
                  {role.title}
                  <small>{role.model}</small>
                  <small>{active.length ? 'Working now' : 'No work recorded at this moment'}</small>
                </span>
              </summary>
              <p>{role.goal}</p>
              <p className="muted">Where this model is set: {role.source}</p>
              {role.leases.length > 0 && <p className="muted">Latest work:</p>}
              {role.leases.slice(0, 5).map((l) => (
                <p className="muted" key={l.id}>
                  {l.state} · {l.model} · {new Date(l.startedUtc).toLocaleString()}
                </p>
              ))}
            </details>
          );
        })}
        <p className="muted">Based on the latest 200 saved pieces of work.</p>
      </details>
    </div>
  );
}
