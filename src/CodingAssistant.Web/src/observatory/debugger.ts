import {
  observedOperation,
  observedWorkBinding,
  workReference,
  leaseRun,
  operationalTrace,
  type ActivityEvent,
  type Lease,
  type OperationalTraceDetail,
} from './observation.ts';

export interface ObservedStep {
  event: ActivityEvent;
  trace: OperationalTraceDetail;
}
export interface InvocationGroup {
  id: string;
  role: string;
  operation: string | null;
  workReference: string | null;
  jobId: string | null;
  model: string | null;
  firstSequence: number;
  lastSequence: number;
  steps: ObservedStep[];
  rounds: { round: number; steps: ObservedStep[] }[];
  outcome: string;
  identityConflict: boolean;
}

// Group by explicit persisted identity only. No timing-based links or invented missing rounds.
export function invocationGroups(
  events: readonly ActivityEvent[],
  leases: ReadonlyMap<string, Lease>,
): InvocationGroup[] {
  const grouped = new Map<string, ObservedStep[]>();
  const invalid = new Set<string>();
  for (const event of events) {
    const trace = operationalTrace(event);
    if (!trace || !event.referenceId) {
      if (
        event.kind === 'ObservatoryInvocationObserved' &&
        event.referenceType === 'ObservatoryInvocation' &&
        event.referenceId
      )
        invalid.add(event.referenceId);
      continue;
    }
    const steps = grouped.get(event.referenceId) ?? [];
    steps.push({ event, trace });
    grouped.set(event.referenceId, steps);
  }
  return [...grouped]
    .map(([id, steps]) => {
      steps.sort((a, b) => a.event.sequence - b.event.sequence);
      const work = new Set<string>();
      const jobs = new Set<string>();
      const actor = steps[0].event.actor;
      const identity = observedOperation(steps[0].event);
      let conflict = invalid.has(id);
      const seenSequences = new Set<number>();
      const rounds = new Map<number, ObservedStep[]>();
      for (const step of steps) {
        if (seenSequences.has(step.event.sequence)) conflict = true;
        seenSequences.add(step.event.sequence);
        const actual = observedOperation(step.event);
        if (
          step.event.actor !== actor ||
          step.event.model !== steps[0].event.model ||
          step.event.sourceSha256 !== steps[0].event.sourceSha256 ||
          JSON.stringify(actual) !== JSON.stringify(identity)
        )
          conflict = true;
        const binding = observedWorkBinding(step.event);
        if (binding) {
          work.add(workReference(binding));
          jobs.add(binding.jobId);
        }
        const lease = step.trace.leaseId ? leases.get(step.trace.leaseId) : undefined;
        if (
          lease &&
          (lease.role !== actor ||
            lease.model !== step.event.model ||
            (lease.sourceSha256 !== undefined && lease.sourceSha256 !== step.event.sourceSha256) ||
            (identity &&
              lease.referenceSha256 !== undefined &&
              lease.referenceSha256 !== identity.referenceSha256))
        )
          conflict = true;
        if (
          lease &&
          binding &&
          (lease.role !== 'SoftwareEngineer' || lease.referenceId !== workReference(binding))
        )
          conflict = true;
        if (
          lease &&
          leaseRun(lease) &&
          (lease.role === 'SoftwareEngineer' ||
            lease.role === 'LeadSoftwareEngineer' ||
            lease.role === 'QaEngineer')
        )
          work.add(lease.referenceId);
        if (actual?.jobId) jobs.add(actual.jobId);
        const list = rounds.get(step.trace.round) ?? [];
        list.push(step);
        rounds.set(step.trace.round, list);
      }
      const linkedLeases = new Set<string>();
      for (const list of rounds.values()) {
        const links = list.filter((s) => s.trace.stage === 'LeaseLinked');
        const link = links[0];
        if (
          links.length > 1 ||
          (link && (!link.trace.leaseId || linkedLeases.has(link.trace.leaseId)))
        )
          conflict = true;
        if (link?.trace.leaseId) {
          linkedLeases.add(link.trace.leaseId);
          if (
            list.some(
              (s) =>
                s.trace.stage === 'ProviderObserved' &&
                (s.trace.leaseId !== link.trace.leaseId || s.event.sequence <= link.event.sequence),
            )
          )
            conflict = true;
        }
      }
      const terminal = steps.filter(
        (s) =>
          ['CandidateAccepted', 'InvocationStopped', 'InvocationCancelled'].includes(
            s.trace.stage,
          ) ||
          (identity?.path === 'DirectRound' && s.trace.stage === 'TransportReturned'),
      );
      if (work.size > 1 || jobs.size > 1 || terminal.length > 1) conflict = true;
      const outcome = conflict
        ? 'Conflicting invocation observations'
        : terminal.length !== 1
          ? 'Terminal outcome unknown'
          : terminal[0].trace.stage === 'TransportReturned'
            ? 'Transport returned · caller validation not established'
            : terminal[0].trace.stage === 'CandidateAccepted'
              ? 'Candidate accepted · save not established'
              : terminal[0].trace.stage === 'InvocationStopped'
                ? 'Invocation stopped'
                : 'Invocation cancelled';
      return {
        id,
        role: conflict ? 'Unknown' : actor,
        operation: conflict ? null : (identity?.id ?? null),
        workReference: !conflict && work.size === 1 && jobs.size <= 1 ? [...work][0] : null,
        jobId: !conflict && jobs.size === 1 ? [...jobs][0] : null,
        model: steps[0].event.model,
        firstSequence: steps[0].event.sequence,
        lastSequence: steps[steps.length - 1].event.sequence,
        steps,
        rounds: [...rounds]
          .sort(([a], [b]) => a - b)
          .map(([round, list]) => ({ round, steps: list })),
        outcome,
        identityConflict: conflict,
      };
    })
    .sort((a, b) => b.lastSequence - a.lastSequence);
}

// One retained round link, with no contradictory invocation identity or lease scope.
// The lease itself can be outside the current cache; do not infer it from time.
export function invocationRoundLink(
  group: InvocationGroup | undefined,
  event: ActivityEvent,
): ActivityEvent | null {
  const trace = operationalTrace(event);
  if (
    !group ||
    group.identityConflict ||
    !trace ||
    event.referenceId !== group.id ||
    trace.round < 1
  )
    return null;
  const links = group.steps.filter(
    (s) => s.trace.round === trace.round && s.trace.stage === 'LeaseLinked' && s.trace.leaseId,
  );
  if (links.length !== 1 || (trace.leaseId !== null && trace.leaseId !== links[0].trace.leaseId))
    return null;
  return links[0].event;
}

export function findInvocations(
  groups: readonly InvocationGroup[],
  query: string,
): InvocationGroup[] {
  const search = query.trim().toLowerCase();
  if (!search) return [...groups];
  return groups.filter((group) =>
    [
      group.id,
      group.role,
      group.operation,
      group.workReference,
      group.jobId,
      group.model,
      group.outcome,
      ...group.steps.flatMap((s) => [String(s.event.sequence), s.trace.stage, s.trace.leaseId]),
    ].some((value) => value?.toLowerCase().includes(search)),
  );
}

// Allowlisted current implementation references, not proof of the running build's revision.
export function implementationPointer(stage: string, direct = false): string | null {
  if (
    direct &&
    [
      'InvocationStarted',
      'RoundStarted',
      'TransportReturned',
      'InvocationStopped',
      'InvocationCancelled',
    ].includes(stage)
  )
    return 'src/CodingAssistant.Agents/AgentInvoker.cs · AgentInvoker.InvokeObservedAsync';
  switch (stage) {
    case 'ProviderObserved':
      return 'src/CodingAssistant.Agents/Ollama/OllamaChatClient.cs · OllamaChatClient.GetResponseAsync';
    case 'LeaseLinked':
      return 'src/CodingAssistant.Agents/AgentInvoker.cs · AgentInvoker.InvokeAsync';
    case 'RoundStarted':
    case 'InvocationStarted':
    case 'TransportReturned':
    case 'TransportRejected':
    case 'ValidationRejected':
    case 'CorrectionAppended':
    case 'ConsultationAppended':
    case 'CandidateAccepted':
    case 'InvocationStopped':
    case 'InvocationCancelled':
      return 'src/CodingAssistant.Agents/AgentPipeline.cs · AgentPipeline.RunAsync';
    default:
      return null;
  }
}

const operationPointers: Record<string, readonly [string, string]> = {
  ProductOwnerInterview: ['product-owner.interview', 'Agents/ProductOwner/ProductOwnerAgent.cs'],
  ProductOwnerSpecification: [
    'product-owner.specification',
    'Agents/ProductOwner/ProductOwnerAgent.cs',
  ],
  ProductOwnerKnowledgeSpecification: [
    'Receipt-bound specification',
    'Agents/Planning/RoleKnowledgePlanningAgent.cs',
  ],
  SolutionArchitectRecommendation: [
    'solution-architect.recommendation',
    'Agents/Planning/PlanningAgents.cs',
  ],
  SolutionArchitectKnowledgeRecommendation: [
    'Receipt-bound architecture',
    'Agents/Planning/KnowledgeArchitect.cs',
  ],
  TechnicalLeadPlan: ['technical-lead.plan', 'Agents/Planning/PlanningAgents.cs'],
  TechnicalLeadKnowledgePlan: [
    'Receipt-bound plan',
    'Agents/Planning/RoleKnowledgePlanningAgent.cs',
  ],
  TechnicalLeadCommunication: [
    'technical-lead.communicate',
    'Agents/Planning/TechnicalLeadCommunicationAgent.cs',
  ],
  TechnicalLeadReorganization: [
    'technical-lead.reorganize',
    'Agents/Planning/TechnicalLeadReorganizationAgent.cs',
  ],
  TechnicalLeadDelegatedTriage: [
    'technical-lead.triage',
    'Agents/Planning/DelegatedTriageAgent.cs',
  ],
  SoftwareEngineerImplementation: [
    'software-engineer.implement',
    'Agents/Engineering/SoftwareEngineerAgent.cs',
  ],
  SoftwareEngineerRepair: ['software-engineer.repair', 'Agents/Engineering/SoftwareRepairAgent.cs'],
  DraftManifest: ['draft.manifest', 'Agents/Drafts/DraftAgents.cs'],
  DraftFile: ['draft.file', 'Agents/Drafts/DraftAgents.cs'],
  HtmlPreview: ['html.preview', 'Agents/Drafts/DraftAgents.cs'],
  LeadFileReview: ['lead-review.file', 'Agents/Review/LeadSourceReviewer.cs'],
  QaFileReview: ['qa-review.file', 'Agents/Review/QaSourceReviewer.cs'],
  RepairRecheck: ['repair.recheck', 'Agents/Engineering/RepairRecheckAgent.cs'],
  LineageRecheck: ['Receipt-bound lineage verdict', 'Application/Review/LineageRecheckExecutor.cs'],
  IssueVerification: ['Receipt-bound issue assessment', 'Application/Review/IssueVerification.cs'],
  BehavioralContractReview: [
    'Receipt-bound evaluator assessment',
    'Application/Execution/BehavioralContractReview.cs',
  ],
  McpFixtureSelection: ['Bound MCP selection', 'Application/Capabilities/McpFixtureService.cs'],
  McpFixtureContinuation: [
    'Bound MCP continuation',
    'Application/Capabilities/McpFixtureService.cs',
  ],
};
export function operationContract(id: string | undefined): readonly [string, string] | null {
  if (!id || !Object.hasOwn(operationPointers, id)) return null;
  const [contract, path] = operationPointers[id];
  return [contract, 'src/CodingAssistant.' + path];
}
