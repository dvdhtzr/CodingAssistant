import type { ActivityEvent, Lease, ProviderMetadata, ContextManifest } from './observation.ts';

/** How well the host actually knows a fact. Every row of the inference readback carries
 * one of these, so the owner is never left to guess whether a number was measured,
 * worked out, approximated, or simply not available.
 *
 * OBSERVED      directly recorded by the host or the provider
 * DERIVED       calculated from recorded data
 * ESTIMATED     approximate, and known to be approximate
 * UNAVAILABLE   not exposed by the model or the provider
 * NOT APPLICABLE not used by this system
 * REQUIRES VERIFICATION cannot be established from what is recorded alone */
export type Confidence =
  'OBSERVED' | 'DERIVED' | 'ESTIMATED' | 'UNAVAILABLE' | 'NOT APPLICABLE' | 'REQUIRES VERIFICATION';

export interface Fact {
  name: string;
  /** Null renders as the status alone: an absent value is never printed as a zero. */
  value: string | null;
  status: Confidence;
  /** Why the status is what it is. Shown for everything the host cannot observe. */
  note?: string;
}
export interface FactSection {
  title: string;
  facts: Fact[];
}

const seconds = (nanoseconds: number | null): string | null =>
  nanoseconds === null ? null : (nanoseconds / 1_000_000_000).toFixed(1) + ' sec';
const count = (value: number | null): string | null =>
  value === null ? null : value.toLocaleString('en-GB');

/** Tokens. Ollama reports exact counts for the prompt and the response, so those are
 * OBSERVED. Everything else we hold is a character count, and a character count is never
 * presented as a token count: it keeps its own name. */
export function tokenFacts(provider: ProviderMetadata | null): Fact[] {
  const completion = provider?.completion ?? null;
  const characters = provider
    ? provider.messages.reduce((sum, message) => sum + message.characters, 0)
    : null;
  return [
    {
      name: 'Input tokens',
      value: count(completion?.promptEvalCount ?? null),
      status: completion?.promptEvalCount == null ? 'UNAVAILABLE' : 'OBSERVED',
      ...(completion?.promptEvalCount == null
        ? { note: 'The provider reported no prompt token count for this round.' }
        : { note: 'Exact: counted by the provider, not estimated from characters.' }),
    },
    {
      name: 'Output tokens',
      value: count(completion?.evalCount ?? null),
      status: completion?.evalCount == null ? 'UNAVAILABLE' : 'OBSERVED',
      ...(completion?.evalCount == null
        ? { note: 'The provider reported no response token count for this round.' }
        : {}),
    },
    {
      name: 'Request characters',
      value: count(characters),
      status: characters === null ? 'UNAVAILABLE' : 'OBSERVED',
      note: 'A character count of the messages sent. This is not a token count.',
    },
    {
      name: 'Messages sent',
      value: provider ? String(provider.messages.length) : null,
      status: provider ? 'OBSERVED' : 'UNAVAILABLE',
    },
    {
      name: 'Model context window',
      value: null,
      status: 'UNAVAILABLE',
      note: 'The host sets num_ctx per purpose. It is not carried to the browser, so it is not shown here rather than guessed.',
    },
  ];
}

/** The context packet: what the host chose to put in front of the model, what it had to
 * cut, and against which budget. The budget and the cuts are measured in characters. */
export function contextFacts(context: ContextManifest | null): Fact[] {
  if (!context)
    return [
      {
        name: 'Context manifest',
        value: null,
        status: 'UNAVAILABLE',
        note: 'This event is not a round start, so no manifest was recorded with it.',
      },
    ];
  const truncated = context.sourceFiles.filter((file) => file.reason !== 'Complete');
  const included = context.sourceFiles.reduce((sum, file) => sum + file.includedCharacters, 0);
  return [
    {
      name: 'Context categories',
      value: String(context.categories.length),
      status: 'OBSERVED',
      note: context.categories.join(' · '),
    },
    {
      name: 'Source files included',
      value: String(context.sourceFiles.length),
      status: 'OBSERVED',
    },
    {
      name: 'Characters included',
      value: count(included) + ' of ' + count(context.totalBudget) + ' budget',
      status: 'DERIVED',
      note: 'Summed from the per-file counts the manifest records. Characters, not tokens.',
    },
    {
      name: 'Truncated material',
      value: truncated.length
        ? truncated.length + ' file' + (truncated.length === 1 ? '' : 's') + ' cut'
        : 'None',
      status: 'OBSERVED',
      ...(truncated.length
        ? {
            note: truncated
              .map(
                (file) =>
                  file.sha256.slice(0, 8) +
                  ' cut to ' +
                  count(file.includedCharacters) +
                  ' of ' +
                  count(file.originalCharacters) +
                  ' (' +
                  (file.reason === 'PerFileLimit' ? 'per-file limit' : 'total budget') +
                  ')',
              )
              .join(' · '),
          }
        : {}),
    },
    {
      name: 'Per-file limit',
      value: count(context.perFileLimit) + ' characters',
      status: 'OBSERVED',
    },
  ];
}

/** Retrieval. The host records which knowledge passages entered the packet. Similarity
 * scores belong to the knowledge search that produced them and are read on the Knowledge
 * page, not invented here. */
export function retrievalFacts(context: ContextManifest | null): Fact[] {
  if (!context)
    return [
      {
        name: 'Retrieval',
        value: null,
        status: 'UNAVAILABLE',
        note: 'No context manifest was recorded with this event.',
      },
    ];
  const passages = context.categories.filter((c) => c === 'KnowledgeReference').length;
  if (passages === 0)
    return [
      {
        name: 'Retrieved passages',
        value: 'Not used',
        status: 'NOT APPLICABLE',
        note: 'This round carried no retrieved knowledge. The context was assembled from the approved specification, architecture, plan and prior source.',
      },
    ];
  return [
    {
      name: 'Retrieved passages',
      value: String(passages),
      status: 'OBSERVED',
      note: 'Passages the host placed in the context packet, in manifest order.',
    },
    {
      name: 'Relevance scores',
      value: null,
      status: 'UNAVAILABLE',
      note: 'Similarity is recorded by the knowledge search that selected these passages, and is read on the Knowledge page. It is not repeated here, where it is not recorded.',
    },
  ];
}

/** Context selection, which is the only truthful stand-in for attention this host has.
 * Internal attention weights are not observable and are reported as such. */
export function selectionFacts(context: ContextManifest | null): Fact[] {
  return [
    {
      name: 'Context selection',
      value: context ? context.categories.length + ' categories, in order' : null,
      status: context ? 'DERIVED' : 'UNAVAILABLE',
      note: 'Which material the host chose, and in what order. This is a selection record, not a measure of what the model attended to.',
    },
    {
      name: 'Internal attention weights',
      value: null,
      status: 'UNAVAILABLE',
      note: 'Not exposed by the provider. No proxy for it is presented as one.',
    },
  ];
}

/** Generation settings. The host sets them per purpose, but they travel no further than
 * the request, so the browser cannot report them for a given round. */
export function generationFacts(provider: ProviderMetadata | null): Fact[] {
  return [
    {
      name: 'Temperature',
      value: null,
      status: 'UNAVAILABLE',
      note: 'Set per purpose by the host and recorded only inside protected captures. Not carried on the observed round.',
    },
    {
      name: 'Maximum output',
      value: null,
      status: 'UNAVAILABLE',
      note: 'Set per purpose by the host. Not carried on the observed round.',
    },
    {
      name: 'Streaming',
      value: provider?.wire ? (provider.wire.streaming ? 'Streamed' : 'Not streamed') : null,
      status: provider?.wire ? 'OBSERVED' : 'UNAVAILABLE',
      ...(provider?.wire
        ? {}
        : { note: 'Recorded only for rounds that used the qualified protocol.' }),
    },
  ];
}

/** What the model itself is. None of this may be guessed from a model name. */
export function modelFacts(event: ActivityEvent, lease: Lease | undefined): Fact[] {
  return [
    { name: 'Model', value: event.model ?? null, status: event.model ? 'OBSERVED' : 'UNAVAILABLE' },
    {
      name: 'Model digest',
      value: lease?.modelDigest ?? null,
      status: lease?.modelDigest ? 'OBSERVED' : 'UNAVAILABLE',
    },
    {
      name: 'Fine-tuning',
      value: 'Not used',
      status: 'NOT APPLICABLE',
      note: 'This host runs installed models unchanged. It performs no fine-tuning and loads no adapter.',
    },
    {
      name: 'Distillation',
      value: null,
      status: 'UNAVAILABLE',
      note: 'The model supplies no distillation metadata.',
    },
    {
      name: 'Quantization',
      value: null,
      status: 'UNAVAILABLE',
      note: 'Not read from the model catalogue. It is not inferred from the model name, which would only look like a fact.',
    },
  ];
}

/** Timing the provider actually reported. Queue wait is not among it. */
export function timingFacts(provider: ProviderMetadata | null): Fact[] {
  const c = provider?.completion ?? null;
  const row = (name: string, value: number | null | undefined): Fact => ({
    name,
    value: seconds(value ?? null),
    status: value == null ? 'UNAVAILABLE' : 'OBSERVED',
  });
  return [
    row('Total duration', c?.totalDuration),
    row('Model load', c?.loadDuration),
    row('Prompt evaluation', c?.promptEvalDuration),
    row('Response generation', c?.evalDuration),
    {
      name: 'Queue wait',
      value: null,
      status: 'UNAVAILABLE',
      note: 'The lease records when a round started and finished, not when it was queued, so a wait cannot be worked out from it.',
    },
    {
      name: 'Outcome',
      value: provider?.outcome ?? null,
      status: provider ? 'OBSERVED' : 'UNAVAILABLE',
    },
  ];
}

/** Grounding. There is no confidence score anywhere in this system, and none is invented:
 * what the host has is review and evidence, which is what this reports. */
export function groundingFacts(lease: Lease | undefined): Fact[] {
  return [
    {
      name: 'Accepted response hash',
      value: lease?.responseSha256 ?? null,
      status: lease?.responseSha256 ? 'OBSERVED' : 'UNAVAILABLE',
      note: 'That a response was accepted by the host contract. Acceptance is not verification.',
    },
    {
      name: 'Model confidence',
      value: null,
      status: 'UNAVAILABLE',
      note: 'The provider reports none, and none is calculated. Grounding is judged by independent review, not by a score.',
    },
    {
      name: 'Claim grounding',
      value: null,
      status: 'REQUIRES VERIFICATION',
      note: 'Whether the claims in this response hold is established by the Lead and QA reviews and the owner classifications on Quality & Delivery, not by this round.',
    },
    {
      name: 'Behavioural verification',
      value: 'Not performed',
      status: 'NOT APPLICABLE',
      note: 'Generated programs are not built or run. Every result here is static only.',
    },
  ];
}

/** The whole readback for one selected round, in the order the owner reads it. */
export function inferenceRound(
  event: ActivityEvent,
  provider: ProviderMetadata | null,
  context: ContextManifest | null,
  lease: Lease | undefined,
): FactSection[] {
  return [
    { title: 'Model', facts: modelFacts(event, lease) },
    { title: 'Timing', facts: timingFacts(provider) },
    { title: 'Tokens and size', facts: tokenFacts(provider) },
    { title: 'Context window', facts: contextFacts(context) },
    { title: 'Context selection', facts: selectionFacts(context) },
    { title: 'Retrieval', facts: retrievalFacts(context) },
    { title: 'Generation settings', facts: generationFacts(provider) },
    { title: 'Evidence and grounding', facts: groundingFacts(lease) },
  ];
}
