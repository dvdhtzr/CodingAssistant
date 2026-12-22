import type { ProductSchemas as S } from './generated/next.generated.ts';
import { safeInteger } from './model.ts';

export const isHash = (value: unknown): value is string =>
  typeof value === 'string' && /^[a-f0-9]{64}$/.test(value);
export const isTopic = (value: unknown): value is string =>
  typeof value === 'string' && /^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/.test(value);
export const requiredTopics = ['technology-stack', 'architecture-style'] as const;
export function record(value: unknown): Record<string, unknown> {
  if (!value || typeof value !== 'object' || Array.isArray(value))
    throw new Error('Invalid saved record');
  return value as Record<string, unknown>;
}
export function text(value: unknown, max = 16000): string {
  if (typeof value !== 'string' || value.length > max) throw new Error('Invalid saved text');
  return value;
}
function bool(value: unknown): boolean {
  if (typeof value !== 'boolean') throw new Error('Invalid boolean');
  return value;
}
function hash(value: unknown): string {
  if (!isHash(value)) throw new Error('Invalid binding');
  return value;
}
function date(value: unknown): string {
  const s = text(value, 80);
  if (!Number.isFinite(Date.parse(s))) throw new Error('Invalid date');
  return s;
}
function nullableDate(value: unknown) {
  return value === null ? null : date(value);
}
function optionalText(value: unknown, max = 2000) {
  return value === null ? null : text(value, max);
}
function array<T>(value: unknown, max: number, map: (value: unknown) => T): T[] {
  if (!Array.isArray(value) || value.length > max) throw new Error('Invalid saved collection');
  return value.map(map);
}
function strings(value: unknown, max = 100, length = 2000): string[] {
  return array(value, max, (x) => text(x, length));
}
function unique<T>(values: T[]): T[] {
  if (new Set(values).size !== values.length) throw new Error('Duplicate saved identity');
  return values;
}

export type Specification = Omit<S['SpecificationView'], 'version'> & { version: number };
export type Message = Omit<S['MessageView'], 'sequence'> & { sequence: number };
export type Interview = Omit<S['InterviewView'], 'lastSequence' | 'messages' | 'specification'> & {
  lastSequence: number;
  messages: Message[];
  specification: Specification | null;
};
function specificationView(value: unknown): Specification {
  const v = record(value);
  const status = text(v.status, 30);
  if (!['Draft', 'Approved', 'Superseded'].includes(status))
    throw new Error('Unknown specification state');
  return {
    version: safeInteger(v.version, 1),
    sha256: hash(v.sha256),
    model: text(v.model, 200),
    content: text(v.content),
    status,
    createdUtc: date(v.createdUtc),
    approvedUtc: nullableDate(v.approvedUtc),
  };
}
export function interviewView(value: unknown, projectId: string): Interview {
  const v = record(value);
  if (v.projectId !== projectId) throw new Error('Wrong project interview');
  const messages = array(v.messages, 27, (raw) => {
    const m = record(raw),
      role = text(m.role, 20);
    if (role !== 'assistant' && role !== 'owner') throw new Error('Invalid conversation role');
    let choice: S['ChoiceView'] = { kind: 'single', options: [] };
    if (m.choice !== null) {
      const c = record(m.choice),
        kind = text(c.kind, 20);
      const options = unique(strings(c.options, 5, 120));
      if (role !== 'assistant' || !['single', 'multiple'].includes(kind) || options.length < 2)
        throw new Error('Invalid choice');
      choice = { kind, options };
    }
    return {
      sequence: safeInteger(m.sequence, 1),
      role,
      content: text(m.content, 3000),
      createdUtc: date(m.createdUtc),
      choice: m.choice === null ? null : choice,
    };
  });
  const lastSequence = safeInteger(v.lastSequence);
  if (
    messages.some(
      (m, i) => m.sequence !== i + 1 || m.role !== (i % 2 === 0 ? 'assistant' : 'owner'),
    ) ||
    lastSequence !== messages.length ||
    (messages.length > 0 && messages.at(-1)?.role !== 'assistant')
  )
    throw new Error('Invalid transcript sequence');
  const model = optionalText(v.model, 200);
  if (messages.length && !model) throw new Error('Missing pinned model');
  return {
    projectId,
    lastSequence,
    messages,
    model,
    readyForSpecification: bool(v.readyForSpecification),
    nextTurnIsFinalAnswer: bool(v.nextTurnIsFinalAnswer),
    specification: v.specification === null ? null : specificationView(v.specification),
  };
}
export function composeAnswer(
  choice: S['ChoiceView'] | null,
  selected: readonly string[],
  custom: string,
): string {
  if (
    choice &&
    (selected.some((s) => !choice.options.includes(s)) ||
      new Set(selected).size !== selected.length ||
      (choice.kind === 'single' && selected.length > 1))
  )
    throw new Error('Invalid selection');
  if (!choice && selected.length) throw new Error('No choice');
  const answer = [selected.join('; '), custom.trim()].filter(Boolean).join('\n');
  if (!answer || answer.length > 2400) throw new Error('Answer must contain 1–2400 characters');
  return answer;
}
export type Decision = Omit<
  S['DecisionView'],
  'revision' | 'schemaVersion' | 'specificationVersion'
> & { revision: number; schemaVersion: number; specificationVersion: number };
export function decisionView(value: unknown, projectId: string): Decision {
  const d = record(value);
  if (d.projectId !== projectId || !isTopic(d.topic)) throw new Error('Wrong decision identity');
  const options = array(d.options, 6, (raw) => {
    const o = record(raw);
    if (!isTopic(o.id)) throw new Error('Invalid option');
    return {
      id: o.id,
      label: text(o.label, 100),
      benefit: text(o.benefit, 500),
      tradeoff: text(o.tradeoff, 500),
      runtimeProfileId: optionalText(o.runtimeProfileId, 80),
    };
  });
  const ids = unique(options.map((o) => o.id)),
    recommendedOptionId = text(d.recommendedOptionId, 80);
  const selectedOptionId = optionalText(d.selectedOptionId, 80);
  if (
    options.length < 2 ||
    !ids.includes(recommendedOptionId) ||
    (selectedOptionId !== null && !ids.includes(selectedOptionId))
  )
    throw new Error('Invalid decision options');
  const status = text(d.status, 40),
    schemaVersion = safeInteger(d.schemaVersion, 1);
  if (schemaVersion !== 1 || !['Proposed', 'Approved', 'Deferred', 'Superseded'].includes(status))
    throw new Error('Unsupported decision');
  return {
    projectId,
    topic: d.topic,
    revision: safeInteger(d.revision, 1),
    schemaVersion,
    specificationVersion: safeInteger(d.specificationVersion, 1),
    specificationSha256: hash(d.specificationSha256),
    proposalSha256: hash(d.proposalSha256),
    recommendedOptionId,
    selectedOptionId,
    rationale: text(d.rationale, 2000),
    options,
    status,
    effectiveStatus: text(d.effectiveStatus, 80),
    specificationCurrent: bool(d.specificationCurrent),
    proposedUtc: date(d.proposedUtc),
    reviewedUtc: nullableDate(d.reviewedUtc),
  };
}
export function decisionsView(value: unknown, projectId: string) {
  const v = record(value);
  if (safeInteger(v.schemaVersion, 1) !== 1) throw new Error('Unsupported decision schema');
  const decisions = array(v.decisions, 1000, (d) => decisionView(d, projectId));
  unique(decisions.map((d) => d.topic + ':' + d.revision));
  return { schemaVersion: 1, decisions };
}
export type Plan = Omit<S['PlanView'], 'revision' | 'specificationVersion'> & {
  revision: number;
  specificationVersion: number;
};
export function planView(value: unknown, projectId: string): Plan {
  const p = record(value),
    o = record(p.outline);
  if (p.projectId !== projectId) throw new Error('Wrong plan project');
  const tasks = array(o.tasks, 8, (v) => {
    const t = record(v);
    if (!isTopic(t.id)) throw new Error('Invalid task identity');
    return {
      id: t.id,
      title: text(t.title, 120),
      description: text(t.description, 600),
      dependsOn: unique(strings(t.dependsOn, 7, 48)),
      acceptanceCriteria: strings(t.acceptanceCriteria, 6, 260),
    };
  });
  unique(tasks.map((t) => t.id));
  if (
    !tasks.length ||
    tasks.some(
      (t, i) =>
        !t.acceptanceCriteria.length ||
        t.dependsOn.some((dep) => !tasks.slice(0, i).some((x) => x.id === dep)),
    )
  )
    throw new Error('Invalid task graph');
  const status = text(p.status, 40);
  if (!['Proposed', 'Approved', 'Superseded'].includes(status))
    throw new Error('Unknown plan state');
  return {
    projectId,
    revision: safeInteger(p.revision, 1),
    specificationVersion: safeInteger(p.specificationVersion, 1),
    specificationSha256: hash(p.specificationSha256),
    architectureSha256: hash(p.architectureSha256),
    planSha256: hash(p.planSha256),
    status,
    effectiveStatus: text(p.effectiveStatus, 80),
    current: bool(p.current),
    createdUtc: date(p.createdUtc),
    approvedUtc: nullableDate(p.approvedUtc),
    model: text(p.model, 200),
    outline: {
      tasks,
      summary: text(o.summary, 1800),
      testStrategy: strings(o.testStrategy, 8, 300),
      risks: strings(o.risks, 8, 300),
    },
  };
}
export function planReadView(value: unknown, projectId: string) {
  const p = record(value),
    a = record(p.architecture);
  if (safeInteger(p.schemaVersion, 1) !== 1) throw new Error('Unsupported plan schema');
  const architecture = {
    status: text(a.status, 80),
    readyForSourceGeneration: bool(a.readyForSourceGeneration),
    architectureSha256: a.architectureSha256 === null ? null : hash(a.architectureSha256),
    blockingTopics: strings(a.blockingTopics, 100, 80),
    approvedChoices: array(a.approvedChoices, 100, (v) => {
      const c = record(v);
      return {
        topic: text(c.topic, 80),
        revision: safeInteger(c.revision, 1),
        proposalSha256: hash(c.proposalSha256),
        selectedOptionId: text(c.selectedOptionId, 80),
        label: text(c.label, 100),
        benefit: text(c.benefit, 500),
        tradeoff: text(c.tradeoff, 500),
        runtimeProfileId: optionalText(c.runtimeProfileId, 80),
      };
    }),
  };
  if (
    architecture.readyForSourceGeneration &&
    (!architecture.architectureSha256 || architecture.blockingTopics.length)
  )
    throw new Error('Invalid readiness');
  return {
    schemaVersion: 1,
    architecture,
    plan: p.plan === null ? null : planView(p.plan, projectId),
    history: array(p.history, 1000, (v) => planView(v, projectId)),
  };
}
export function currentDecision(d: Decision, spec: Specification | null): boolean {
  return (
    !!spec &&
    spec.status === 'Approved' &&
    d.specificationCurrent &&
    d.specificationSha256 === spec.sha256 &&
    d.specificationVersion === spec.version
  );
}
export function decisionReview(
  d: Decision,
  action: 'Approve' | 'Defer',
  selected: string | null,
): S['ReviewArchitectureRequest'] {
  if (
    d.status !== 'Proposed' ||
    !d.specificationCurrent ||
    !isHash(d.proposalSha256) ||
    (action === 'Approve' ? !d.options.some((o) => o.id === selected) : selected !== null)
  )
    throw new Error('Invalid review binding');
  return {
    schemaVersion: d.schemaVersion,
    expectedRevision: d.revision,
    proposalSha256: d.proposalSha256,
    action,
    selectedOptionId: selected,
    confirmation: (action === 'Approve' ? 'APPROVE ' : 'DEFER ') + d.proposalSha256,
  };
}
export function planApproval(p: Plan): S['ApprovePlanRequest'] {
  if (!p.current || p.status !== 'Proposed' || !isHash(p.planSha256))
    throw new Error('Invalid plan approval binding');
  return {
    schemaVersion: 1,
    expectedRevision: p.revision,
    planSha256: p.planSha256,
    confirmation: 'APPROVE ' + p.planSha256,
  };
}
