import type { ProductSchemas } from './generated/product.generated.ts';

export type Project = Omit<ProductSchemas['ProjectView'], 'revision'> & { revision: number };
export type KnowledgeMetadata = {
  profile?: string;
  profileVersion?: number;
  profileDigest?: string;
  registryDigest?: string;
  language?: string;
  version?: string;
  framework?: string;
  frameworkVersion?: string;
  authority?: string;
  provenance?: string;
  cacheStatus?: string;
  purpose?: string;
  snapshotSha256?: string;
  snapshotCount?: number;
  querySha256?: string;
  rankingProtocol?: string;
  sourceCount?: number;
  candidateCount?: number;
  resultCount?: number;
  contextCharacters?: number;
  chosenCount?: number;
  skippedCount?: number;
  empty?: boolean;
  nearestOnly?: boolean;
  proceededWithoutKnowledge?: boolean;
  failureReason?: string;
};
export type Activity = Pick<
  ProductSchemas['ActivityEventView'],
  'actor' | 'kind' | 'category' | 'label' | 'origin' | 'createdUtc'
> & {
  sequence: number;
  toActor?: string | null;
  referenceType?: string | null;
  referenceId?: string | null;
  knowledge?: KnowledgeMetadata;
};
export type Feed = { cursor: number; events: readonly Activity[]; omitted: number };
export const blankFeed = (): Feed => ({ cursor: 0, events: [], omitted: 0 });
export const validId = (value: unknown): value is string =>
  typeof value === 'string' && /^[a-f0-9]{32}$/.test(value);

export function safeInteger(value: unknown, min = 0): number {
  const number =
    typeof value === 'string' && /^(0|[1-9][0-9]*)$/.test(value) ? Number(value) : value;
  if (typeof number !== 'number' || !Number.isSafeInteger(number) || number < min)
    throw new Error('Invalid numeric wire value');
  return number;
}

function object(value: unknown): Record<string, unknown> {
  if (!value || typeof value !== 'object' || Array.isArray(value))
    throw new Error('Invalid object');
  return value as Record<string, unknown>;
}

function string(value: unknown, max = 8000): string {
  if (typeof value !== 'string' || value.length > max) throw new Error('Invalid text');
  return value;
}

function date(value: unknown): string {
  const text = string(value, 60);
  if (!Number.isFinite(Date.parse(text))) throw new Error('Invalid date');
  return text;
}

function languageTarget(value: unknown): ProductSchemas['ProjectLanguageTarget'] | null {
  if (value == null) return null;
  const target = object(value);
  const language = safeInteger(target.language);
  const stability = safeInteger(target.stability);
  if (language > 4 || stability > 1) throw new Error('Invalid project language target');
  return {
    language,
    languageVersion: string(target.languageVersion, 16),
    runtimeFamily: string(target.runtimeFamily, 80),
    stability,
  };
}

function frameworkTarget(value: unknown): ProductSchemas['ProjectFrameworkTarget'] | null {
  if (value == null) return null;
  const target = object(value);
  const framework = safeInteger(target.framework);
  if (framework > 1) throw new Error('Invalid project framework target');
  return { framework, frameworkVersion: string(target.frameworkVersion, 16) };
}

function nullableDigest(value: unknown): string | null {
  return value == null ? null : string(value, 64);
}

function boundedInteger(value: unknown, max: number): number | undefined {
  const number =
    typeof value === 'number' ? value : typeof value === 'string' ? Number(value) : NaN;
  return Number.isSafeInteger(number) && number >= 0 && number <= max ? number : undefined;
}

export function isKnowledgeActivity(kind: string): boolean {
  const normalized = kind.toLowerCase();
  return normalized.includes('knowledge') || normalized.startsWith('documentation');
}

function knowledgeMetadata(kind: string, payload: unknown): KnowledgeMetadata | undefined {
  if (!isKnowledgeActivity(kind)) return undefined;
  if (!payload || typeof payload !== 'object' || Array.isArray(payload)) return undefined;
  const raw = payload as Record<string, unknown>;
  const text = (name: string, max: number) =>
    typeof raw[name] === 'string' && raw[name].length > 0 && raw[name].length <= max
      ? raw[name]
      : undefined;
  const flag = (name: string) => (typeof raw[name] === 'boolean' ? raw[name] : undefined);
  const metadata: KnowledgeMetadata = {
    profile: text('profile', 120),
    profileVersion: boundedInteger(raw.profileVersion, 100_000),
    profileDigest: text('profileDigest', 64),
    registryDigest: text('registryDigest', 64),
    language: text('language', 40),
    version: text('version', 40),
    framework: text('framework', 40),
    frameworkVersion: text('frameworkVersion', 40),
    authority: text('authority', 80),
    provenance: text('provenance', 80),
    cacheStatus: text('cacheStatus', 40),
    purpose: text('purpose', 80),
    snapshotSha256: text('snapshotSha256', 64),
    snapshotCount: boundedInteger(raw.snapshotCount, 64),
    querySha256: text('QuerySha256', 64) ?? text('querySha256', 64),
    rankingProtocol: text('rankingProtocol', 80) ?? text('RankingProtocol', 80),
    sourceCount: boundedInteger(raw.sourceCount ?? raw.SourceCount, 64),
    candidateCount: boundedInteger(raw.candidateCount ?? raw.CandidateCount, 1_000),
    resultCount: boundedInteger(raw.resultCount ?? raw.ResultCount, 64),
    contextCharacters: boundedInteger(raw.contextCharacters ?? raw.ContextCharacters, 100_000),
    chosenCount: Array.isArray(raw.chosen) ? Math.min(raw.chosen.length, 64) : undefined,
    skippedCount: Array.isArray(raw.skipped) ? Math.min(raw.skipped.length, 64) : undefined,
    empty: flag('empty'),
    nearestOnly: flag('nearestOnly'),
  };
  metadata.proceededWithoutKnowledge = metadata.empty === true;
  const retained = Object.fromEntries(
    Object.entries(metadata).filter(([, value]) => value !== undefined),
  ) as KnowledgeMetadata;
  return Object.keys(retained).length > 0 ? retained : undefined;
}

export function projectView(raw: unknown, expected?: string): Project {
  const p = object(raw);
  if (!validId(p.id) || (expected !== undefined && p.id !== expected))
    throw new Error('Invalid project identity');
  return {
    id: p.id,
    title: string(p.title, 140),
    objective: string(p.objective, 4000),
    createdUtc: date(p.createdUtc),
    revision: safeInteger(p.revision),
    languageTarget: languageTarget(p.languageTarget),
    languageTargetDigest: nullableDigest(p.languageTargetDigest),
    frameworkTarget: frameworkTarget(p.frameworkTarget),
    frameworkTargetDigest: nullableDigest(p.frameworkTargetDigest),
  };
}

export function projectList(raw: unknown): Project[] {
  if (!Array.isArray(raw) || raw.length > 100) throw new Error('Invalid project list');
  const rows = raw.map((p) => projectView(p));
  if (new Set(rows.map((p) => p.id)).size !== rows.length)
    throw new Error('Duplicate project identity');
  return rows;
}

export function statusView(raw: unknown): ProductSchemas['StatusView'] {
  const p = object(raw);
  if (
    p.product !== 'CodingAssistant' ||
    p.generation !== 'v2' ||
    p.localOnly !== true ||
    p.executionEnabled !== false
  )
    throw new Error('Unexpected Host status');
  return { product: p.product, generation: p.generation, localOnly: true, executionEnabled: false };
}

export function featureView(raw: unknown): ProductSchemas['FeatureAvailabilityView'] {
  const p = object(raw);
  const {
    knowledgeEnabled,
    mcpFixtureEnabled,
    observatoryEnabled,
    observatoryRoleCoverageEnabled,
    observatoryProtectedCaptureEnabled,
    documentationFetchEnabled,
  } = p;
  if (
    typeof knowledgeEnabled !== 'boolean' ||
    typeof mcpFixtureEnabled !== 'boolean' ||
    typeof observatoryEnabled !== 'boolean' ||
    typeof observatoryRoleCoverageEnabled !== 'boolean' ||
    typeof observatoryProtectedCaptureEnabled !== 'boolean' ||
    typeof documentationFetchEnabled !== 'boolean' ||
    // Reading documentation is part of knowledge, so it cannot be on while knowledge is off.
    (documentationFetchEnabled && !knowledgeEnabled) ||
    ((observatoryRoleCoverageEnabled || observatoryProtectedCaptureEnabled) && !observatoryEnabled)
  )
    throw new Error('Invalid feature availability');
  return {
    knowledgeEnabled,
    mcpFixtureEnabled,
    observatoryEnabled,
    observatoryRoleCoverageEnabled,
    observatoryProtectedCaptureEnabled,
    documentationFetchEnabled,
  };
}

export function appendActivity(
  feed: Feed,
  raw: unknown,
  cap = 500,
): { feed: Feed; complete: boolean; changed: boolean } {
  const page = object(raw);
  if (!Array.isArray(page.events) || page.events.length > 200)
    throw new Error('Invalid activity page');
  let cursor = feed.cursor;
  const rows: Activity[] = page.events.map((value) => {
    const event = object(value);
    const sequence = safeInteger(event.sequence, 1);
    if (sequence <= cursor) throw new Error('Activity sequence out of order');
    cursor = sequence;
    // Do not retain raw payload, source text, protected content or credentials. Only bounded
    // explicit handoff reference metadata may be retained; absent/invalid references establish no edge.
    const optional = (value: unknown, max: number) =>
      typeof value === 'string' && value.length > 0 && value.length <= max ? value : null;
    const eventKind = string(event.kind, 120);
    const knowledge = knowledgeMetadata(eventKind, event.payload);
    if (
      knowledge &&
      event.referenceType === 'error-code' &&
      typeof event.referenceId === 'string' &&
      event.referenceId.length > 0 &&
      event.referenceId.length <= 120
    ) {
      knowledge.failureReason = event.referenceId;
    }
    return {
      sequence,
      actor: string(event.actor, 80),
      kind: eventKind,
      category: string(event.category, 80),
      label: string(event.label, 8000),
      origin: string(event.origin, 80),
      createdUtc: date(event.createdUtc),
      toActor: optional(event.toActor, 80),
      referenceType: optional(event.referenceType, 60),
      referenceId: optional(event.referenceId, 200),
      ...(knowledge ? { knowledge } : {}),
    };
  });
  if (safeInteger(page.nextAfter) !== cursor) throw new Error('Invalid activity cursor');
  const all = [...feed.events, ...rows];
  const removed = Math.max(0, all.length - cap);
  return {
    feed: { cursor, events: all.slice(removed), omitted: feed.omitted + removed },
    complete: rows.length < 200,
    changed: rows.length > 0,
  };
}

export function defaultTitle(objective: string): string {
  return objective.trim().replace(/\s+/g, ' ').slice(0, 140).trim();
}

export type Destination =
  | 'journey'
  | 'collaborate'
  | 'floor'
  | 'team'
  | 'home'
  | 'guide'
  | 'conversation'
  | 'planning'
  | 'engineering'
  | 'quality'
  | 'activity'
  | 'knowledge'
  | 'mcp'
  | 'observatory'
  | 'coordination';
export const primaryDestinations = [
  { id: 'home', label: 'Overview', name: 'Overview', glyph: '⌂' },
  { id: 'conversation', label: 'Product Owner', name: 'Product Owner', glyph: '◫' },
  { id: 'team', label: 'Team', name: 'Team', glyph: '◎' },
  { id: 'engineering', label: 'Engineering', name: 'Engineering', glyph: '⚒' },
  { id: 'quality', label: 'Quality & Delivery', name: 'Quality & Delivery', glyph: '▤' },
  { id: 'activity', label: 'History', name: 'History', glyph: '◷' },
] as const satisfies readonly { id: Destination; label: string; name: string; glyph: string }[];
export const resourceDestinations = [
  { id: 'floor', name: 'Engineering Floor' },
  { id: 'knowledge', name: 'Knowledge' },
  { id: 'mcp', name: 'Capabilities (MCP)' },
] as const satisfies readonly { id: Destination; name: string }[];
/** Observatory destinations, now rendered in the shell instead of a second bundle.
 * The Host still serves the standalone /observatory route unchanged. */
export const observeDestinations = [
  { id: 'observatory', name: 'Inference Observatory' },
  { id: 'coordination', name: 'Repair coordination' },
] as const satisfies readonly { id: Destination; name: string }[];
const destinations = new Set<Destination>([
  'journey',
  'collaborate',
  'floor',
  'team',
  'home',
  'guide',
  'conversation',
  'planning',
  'engineering',
  'quality',
  'activity',
  'knowledge',
  'mcp',
  'observatory',
  'coordination',
]);
export type Navigation = { projectId: string; destination: Destination };
export function readNavigation(hash: string): Navigation {
  const params = new URLSearchParams(hash.replace(/^#/, ''));
  const id = params.get('project');
  const dest = params.get('view') as Destination;
  return {
    projectId: validId(id) ? id : '',
    destination: validId(id) && destinations.has(dest) ? dest : 'home',
  };
}
export function navigationHash(nav: Navigation): string {
  if (!validId(nav.projectId)) return '#';
  return '#project=' + nav.projectId + '&view=' + nav.destination;
}
