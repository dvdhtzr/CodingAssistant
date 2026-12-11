import { observedOperation, observedWorkBinding, workReference, operationalTrace, type ActivityEvent, type Lease, type OperationalTraceDetail } from './observation.ts';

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
}

// Group by explicit persisted identity only. No timing-based links or invented missing rounds.
export function invocationGroups(events: readonly ActivityEvent[], leases: ReadonlyMap<string, Lease>): InvocationGroup[] {
  const grouped = new Map<string, ObservedStep[]>();
  for (const event of events) {
    const trace = operationalTrace(event);
    if (!trace || !event.referenceId) continue;
    const steps = grouped.get(event.referenceId) ?? [];
    steps.push({ event, trace });
    grouped.set(event.referenceId, steps);
  }
  return [...grouped].map(([id, steps]) => {
    steps.sort((a, b) => a.event.sequence - b.event.sequence);
    const work = new Set<string>();
    const jobs = new Set<string>();
    const actor = steps[0].event.actor;
    const identity = observedOperation(steps[0].event);
    let conflict = false;
    const rounds = new Map<number, ObservedStep[]>();
    for (const step of steps) {
      const actual = observedOperation(step.event);
      if (step.event.actor !== actor || step.event.model !== steps[0].event.model ||
          step.event.sourceSha256 !== steps[0].event.sourceSha256 ||
          JSON.stringify(actual) !== JSON.stringify(identity)) conflict = true;
      const binding = observedWorkBinding(step.event);
      if (binding) {
        work.add(workReference(binding));
        jobs.add(binding.jobId);
      }
      const lease = step.trace.leaseId ? leases.get(step.trace.leaseId) : undefined;
      if (lease && (lease.role !== actor || lease.model !== step.event.model)) conflict = true;
      if (lease && binding && (lease.role !== 'SoftwareEngineer' || lease.referenceId !== workReference(binding))) conflict = true;
      if (lease?.role === 'SoftwareEngineer' && /^engineering:[a-f0-9]{32}:[a-zA-Z0-9_-]{1,48}$/.test(lease.referenceId))
        work.add(lease.referenceId);
      const list = rounds.get(step.trace.round) ?? [];
      list.push(step);
      rounds.set(step.trace.round, list);
    }
    const terminal = steps.filter(s => ['CandidateAccepted', 'InvocationStopped', 'InvocationCancelled'].includes(s.trace.stage) ||
      (identity?.path === 'DirectRound' && s.trace.stage === 'TransportReturned'));
    const outcome = conflict ? 'Conflicting invocation observations'
      : terminal.length !== 1 ? 'Terminal outcome unknown'
      : terminal[0].trace.stage === 'TransportReturned' ? 'Transport returned · caller validation not established'
      : terminal[0].trace.stage === 'CandidateAccepted' ? 'Candidate accepted · save not established'
      : terminal[0].trace.stage === 'InvocationStopped' ? 'Invocation stopped' : 'Invocation cancelled';
    return { id, role: conflict ? 'Unknown' : actor, operation: conflict ? null : identity?.id ?? null, workReference: !conflict && work.size === 1 && jobs.size <= 1 ? [...work][0] : null,
      jobId: !conflict && work.size === 1 && jobs.size === 1 ? [...jobs][0] : null,
      model: steps[0].event.model, firstSequence: steps[0].event.sequence,
      lastSequence: steps[steps.length - 1].event.sequence, steps,
      rounds: [...rounds].sort(([a], [b]) => a - b).map(([round, list]) => ({ round, steps: list })), outcome };
  }).sort((a, b) => b.lastSequence - a.lastSequence);
}

export function findInvocations(groups: readonly InvocationGroup[], query: string): InvocationGroup[] {
  const search = query.trim().toLowerCase();
  if (!search) return [...groups];
  return groups.filter(group => [group.id, group.role, group.operation, group.workReference, group.jobId, group.model, group.outcome,
    ...group.steps.flatMap(s => [String(s.event.sequence), s.trace.stage, s.trace.leaseId])]
    .some(value => value?.toLowerCase().includes(search)));
}

// Allowlisted current implementation references, not proof of the running build's revision.
export function implementationPointer(stage: string, direct = false): string | null {
  if (direct && ['InvocationStarted', 'RoundStarted', 'TransportReturned', 'InvocationStopped', 'InvocationCancelled'].includes(stage))
    return 'v2/src/CodingAssistant.Agents/AgentInvoker.cs · AgentInvoker.InvokeObservedAsync';
  switch (stage) {
    case 'ProviderObserved': return 'v2/src/CodingAssistant.Agents/Ollama/OllamaChatClient.cs · OllamaChatClient.GetResponseAsync';
    case 'LeaseLinked': return 'v2/src/CodingAssistant.Agents/AgentInvoker.cs · AgentInvoker.InvokeAsync';
    case 'RoundStarted':
    case 'InvocationStarted':
    case 'TransportReturned':
    case 'TransportRejected':
    case 'ValidationRejected':
    case 'CorrectionAppended':
    case 'ConsultationAppended':
    case 'CandidateAccepted':
    case 'InvocationStopped':
    case 'InvocationCancelled': return 'v2/src/CodingAssistant.Agents/AgentPipeline.cs · AgentPipeline.RunAsync';
    default: return null;
  }
}
