import type { Activity } from './model.ts';
import type { JourneyStage, JourneyStatus } from './journeyModel.ts';
import { floorRoles, hubRole, type FloorRole } from './floorModel.ts';
import type { KnowledgeMetadata } from './model.ts';

/** What the Overview map says about one role. Derived only from saved readback: an
 * unavailable readback is reported as unavailable, never as a quiet or idle role. */
export type StationState =
  'ACTIVE' | 'REVIEWING' | 'WAITING' | 'COMPLETE' | 'BLOCKED' | 'NOT STARTED' | 'UNAVAILABLE';

export const roleDisplayName: Record<FloorRole, string> = {
  ProductOwner: 'Product Owner',
  SolutionArchitect: 'Solution Architect',
  TechnicalLead: 'Technical Lead',
  SoftwareEngineer: 'Software Engineer',
  LeadSoftwareEngineer: 'Lead Software Engineer',
  QaEngineer: 'QA Engineer',
};

/** Stage order as `JourneyStage` declares it. A role whose own stages are behind the
 * current stage has finished its part, but only if it has recorded work. */
const stageOrder: readonly JourneyStage[] = [
  'discovery',
  'requirements',
  'architecture',
  'plan',
  'implementation',
  'review',
  'recovery',
  'delivery',
];
const roleStages: Record<FloorRole, readonly JourneyStage[]> = {
  ProductOwner: ['discovery', 'requirements'],
  SolutionArchitect: ['architecture'],
  TechnicalLead: ['plan', 'recovery'],
  SoftwareEngineer: ['implementation', 'recovery'],
  LeadSoftwareEngineer: ['review'],
  QaEngineer: ['review'],
};
const reviewers: readonly FloorRole[] = ['LeadSoftwareEngineer', 'QaEngineer', 'TechnicalLead'];

/** Saved evidence for one role. Every field comes from a validated readback. */
export type RoleEvidence = {
  /** Inference leases recorded as Active for this role. */
  activeLeases: number;
  /** Every lease recorded for this role in the bounded readback. */
  recordedLeases: number;
  /** Titles of saved run tasks that are Running and assigned to this role. */
  assignments: readonly string[];
};
export type JourneyFacts = {
  stage: JourneyStage;
  status: JourneyStatus;
  /** The journey's own role label, such as `Software Engineer` or `Engineering team`. */
  role: string;
};
export type StationReading = { state: StationState; detail: string };

/** True only when the readback behind the map is current and settled. */
export function stationsReadable(activityStatus: string, fresh: boolean): boolean {
  return fresh && !['Stale', 'Connecting', 'Catching up'].includes(activityStatus);
}

export function stationReading(
  role: FloorRole,
  evidence: RoleEvidence,
  journey: JourneyFacts,
  readable: boolean,
): StationReading {
  if (!readable) return { state: 'UNAVAILABLE', detail: 'Readback unavailable' };
  if (journey.status === 'uncertain')
    return { state: 'UNAVAILABLE', detail: 'Saved state needs a refresh' };
  const named = journey.role === roleDisplayName[role];
  const reviewing = reviewers.includes(role) && journey.stage === 'review';
  if (evidence.assignments.length)
    return {
      state: reviewing ? 'REVIEWING' : 'ACTIVE',
      detail: evidence.assignments.join(' · '),
    };
  if (evidence.activeLeases > 0)
    return {
      state: reviewing ? 'REVIEWING' : 'ACTIVE',
      detail: evidence.activeLeases + ' active lease' + (evidence.activeLeases === 1 ? '' : 's'),
    };
  if (named && journey.status === 'running')
    return { state: reviewing ? 'REVIEWING' : 'ACTIVE', detail: 'Working now' };
  if (named && journey.status === 'queued') return { state: 'WAITING', detail: 'Starting' };
  if (named && ['blocked', 'failed', 'stopped'].includes(journey.status))
    return { state: 'BLOCKED', detail: 'Needs attention on its page' };
  if (journey.status === 'source-only-complete')
    return evidence.recordedLeases
      ? { state: 'COMPLETE', detail: 'Finished' }
      : { state: 'NOT STARTED', detail: 'No recorded work' };
  // The Product Owner coordinates at every stage, so its stages never put it behind.
  if (role !== hubRole) {
    const current = stageOrder.indexOf(journey.stage);
    const last = Math.max(...roleStages[role].map((stage) => stageOrder.indexOf(stage)));
    if (current > last && evidence.recordedLeases)
      return { state: 'COMPLETE', detail: 'Finished its part' };
  }
  if (role === hubRole && journey.status === 'owner-action')
    return { state: 'WAITING', detail: 'Waiting for your decision' };
  if (!evidence.recordedLeases) return { state: 'NOT STARTED', detail: 'No recorded work' };
  return { state: 'WAITING', detail: 'No work recorded at this moment' };
}

/** A connection is drawn only for real coordination: never as decoration. The hub is
 * always one end, so no spoke-to-spoke edge can be expressed. */
export function stationEngaged(reading: StationReading): boolean {
  return ['ACTIVE', 'REVIEWING', 'BLOCKED'].includes(reading.state);
}

export type StreamFilter = 'All' | 'Team' | 'Engineering' | 'Diagnostics';
export const streamFilters: readonly StreamFilter[] = ['All', 'Team', 'Engineering', 'Diagnostics'];
export function streamMatches(event: Activity, filter: StreamFilter): boolean {
  // ActivityCatalog has four authoritative categories: Team, Engineering, Diagnostics
  // and System. System and unknown categories stay visible under All.
  return filter === 'All' || event.category === filter;
}

/** Everything the console may copy. Raw prompts, model responses, source text, owner
 * tokens and protected capture contents are not in frontend state and are not read here:
 * `appendActivity` already drops them at the wire boundary. */
export type DiagnosticInput = {
  capturedUtc: string;
  route: string;
  projectId: string;
  projectTitle: string;
  projectObjective: string | null;
  runId: string | null;
  runState: string | null;
  runPhase: string | null;
  runErrorCode: string | null;
  runModel: string | null;
  runCreatedUtc: string | null;
  runUpdatedUtc: string | null;
  planSha256: string | null;
  specificationSha256: string | null;
  architectureSha256: string | null;
  stage: string;
  status: string;
  activeRole: string;
  hostLocalOnly: boolean;
  hostExecutionEnabled: boolean;
  connection: string;
  checkedUtc: string | null;
  omitted: number;
  frozen: boolean;
  paused: boolean;
  filter: StreamFilter;
  selection: string | null;
  /** The rows the inspector draws for the selected object, as it drew them. Each one is
      an identifier, state, count, hash or timestamp the page already derived; the
      inspector reads nothing of its own, so this cannot carry more than the page shows. */
  selectionFacts: readonly { label: string; value: string }[];
  tasks: readonly {
    ordinal: number;
    id: string;
    title: string;
    state: string;
    summary: string | null;
    startedUtc: string | null;
    completedUtc: string | null;
  }[];
  runEvents: readonly {
    sequence: number;
    kind: string;
    detail: string;
    createdUtc: string;
  }[];
  roles: readonly { role: string; state: string; detail: string; model: string }[];
  knowledgeEvents: readonly {
    sequence: number;
    kind: string;
    referenceType: string | null;
    referenceId: string | null;
    createdUtc: string;
    knowledge?: KnowledgeMetadata;
  }[];
  events: readonly Activity[];
};

const line = (label: string, value: string | number | boolean | null) =>
  label + ': ' + (value === null || value === '' ? '—' : String(value));

export function knowledgeSummary(metadata: KnowledgeMetadata | undefined): string {
  if (!metadata) return '';
  const rows: string[] = [];
  if (metadata.profile) rows.push('profile ' + metadata.profile);
  if (metadata.profileVersion !== undefined) rows.push('profile v' + metadata.profileVersion);
  if (metadata.language && metadata.version) rows.push(metadata.language + ' ' + metadata.version);
  if (metadata.framework)
    rows.push(
      'framework ' +
        metadata.framework +
        (metadata.frameworkVersion ? ' ' + metadata.frameworkVersion : ''),
    );
  if (metadata.authority) rows.push('authority ' + metadata.authority);
  if (metadata.provenance) rows.push('provenance ' + metadata.provenance);
  if (metadata.cacheStatus) rows.push('cache ' + metadata.cacheStatus);
  if (metadata.snapshotSha256) rows.push('snapshot ' + metadata.snapshotSha256);
  if (metadata.snapshotCount !== undefined) rows.push('snapshots ' + metadata.snapshotCount);
  if (metadata.querySha256) rows.push('query ' + metadata.querySha256);
  if (metadata.rankingProtocol) rows.push('ranking ' + metadata.rankingProtocol);
  if (metadata.candidateCount !== undefined) rows.push('candidates ' + metadata.candidateCount);
  if (metadata.resultCount !== undefined) rows.push('results ' + metadata.resultCount);
  if (metadata.contextCharacters !== undefined)
    rows.push('context ' + metadata.contextCharacters + ' chars');
  if (metadata.chosenCount !== undefined) rows.push('selected ' + metadata.chosenCount);
  if (metadata.skippedCount !== undefined) rows.push('skipped ' + metadata.skippedCount);
  if (metadata.proceededWithoutKnowledge) rows.push('proceeded without knowledge');
  if (metadata.failureReason) rows.push('failure ' + metadata.failureReason);
  return rows.join(' · ');
}

/** A fixed, auditable text block. No field is included that is not named here. */
export function diagnosticReport(input: DiagnosticInput): string {
  const rows = [
    '=== CODINGASSISTANT DIAGNOSTICS ===',
    line('Captured', input.capturedUtc),
    line('Route', input.route),
    '',
    '--- PROJECT ---',
    line('Project', input.projectTitle),
    line('Project id', input.projectId),
    line('Objective', input.projectObjective),
    '',
    '--- RUN ---',
    line('Run id', input.runId),
    line('Run state', input.runState),
    line('Run phase', input.runPhase),
    line('Run error code', input.runErrorCode),
    line('Run model', input.runModel),
    line('Run created', input.runCreatedUtc),
    line('Run updated', input.runUpdatedUtc),
    line('Plan sha256', input.planSha256),
    line('Specification sha256', input.specificationSha256),
    line('Architecture sha256', input.architectureSha256),
    '',
    '--- WORKFLOW ---',
    line('Stage', input.stage),
    line('Status', input.status),
    line('Active role', input.activeRole),
    line('Selection', input.selection),
    '',
    ...(input.selectionFacts.length
      ? ['--- SELECTED OBJECT ---', ...input.selectionFacts.map((f) => line(f.label, f.value)), '']
      : []),
    '--- ENGINEERING TASKS ---',
    ...(input.tasks.length
      ? input.tasks.map(
          (task) =>
            `#${task.ordinal + 1} ${task.id} [${task.state}] ${task.title}` +
            (task.summary ? ` · ${task.summary}` : '') +
            ` · started ${task.startedUtc ?? '—'} · completed ${task.completedUtc ?? '—'}`,
        )
      : ['No engineering tasks in the current run.']),
    '',
    '--- RUN EVENTS (host-recorded) ---',
    ...(input.runEvents.length
      ? input.runEvents.map(
          (event) => `#${event.sequence} ${event.createdUtc} ${event.kind} · ${event.detail}`,
        )
      : ['No run events in the current readback.']),
    '',
    '--- HOST ---',
    line('Local-only', input.hostLocalOnly),
    line('Execution enabled', input.hostExecutionEnabled),
    line('Live connection', input.connection),
    line('Last read', input.checkedUtc),
    line('Display paused', input.paused),
    line('Display frozen', input.frozen),
    '',
    '--- KNOWLEDGE DIAGNOSTICS ---',
    ...((input.knowledgeEvents ?? []).length
      ? (input.knowledgeEvents ?? []).map(
          (event) =>
            `#${event.sequence} ${event.createdUtc} ${event.kind}` +
            (event.referenceType && event.referenceId
              ? ` · ${event.referenceType} ${event.referenceId}`
              : '') +
            (knowledgeSummary(event.knowledge) ? ' · ' + knowledgeSummary(event.knowledge) : ''),
        )
      : ['No host-recorded knowledge diagnostics in the current readback.']),
    '',
    '--- ROLES ---',
    ...input.roles.map((r) => `${r.role} [${r.state}] ${r.detail} · model ${r.model}`),
    '',
    `--- EVENTS (filter ${input.filter}, ${input.events.length} shown, ${input.omitted} earlier retained on the Host) ---`,
    ...input.events.map(
      (e) =>
        `#${e.sequence} ${e.createdUtc} ${e.actor} · ${e.category} · ${e.origin} · ${e.kind} · ${e.label}` +
        (e.toActor ? ' → ' + e.toActor : '') +
        (e.referenceType && e.referenceId ? ` · ${e.referenceType} ${e.referenceId}` : ''),
    ),
  ];
  if (!input.events.length) rows.push('No events shown.');
  rows.push('', '=== END ===');
  return rows.join('\n');
}

export const diagnosticRoles = floorRoles;
