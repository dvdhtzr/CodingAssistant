// The inference readback may only say what the host actually knows. These tests hold it
// to that: an exact count only where the provider counted, a character count never named
// as tokens, and no guess where the provider tells us nothing.
import test from 'node:test';
import assert from 'node:assert/strict';
import {
  contextFacts,
  generationFacts,
  groundingFacts,
  inferenceRound,
  modelFacts,
  retrievalFacts,
  selectionFacts,
  timingFacts,
  tokenFacts,
  type Fact,
} from '../src/observatory/observability.ts';
import type {
  ActivityEvent,
  ContextManifest,
  Lease,
  ProviderMetadata,
} from '../src/observatory/observation.ts';

const hash = (c: string) => c.repeat(64);
const event = (model: string | null = 'qwen3.5:9b') =>
  ({
    sequence: 7,
    actor: 'SolutionArchitect',
    kind: 'ObservatoryInvocationObserved',
    category: 'Engineering',
    label: 'Round started',
    origin: 'HostObservation',
    createdUtc: '2026-12-24T20:14:12Z',
    model,
  }) as unknown as ActivityEvent;

const provider = (over: Partial<ProviderMetadata> = {}): ProviderMetadata => ({
  messages: [
    { role: 'system', characters: 1200 },
    { role: 'user', characters: 4800 },
  ],
  requestBytes: 6400,
  outcome: 'AnswerReturned',
  httpStatus: 200,
  completion: {
    done: true,
    doneReason: 'stop',
    promptEvalCount: 8240,
    evalCount: 1180,
    totalDuration: 41_800_000_000,
    loadDuration: 2_400_000_000,
    promptEvalDuration: 9_100_000_000,
    evalDuration: 30_300_000_000,
  },
  ...over,
});

const manifest = (over: Partial<ContextManifest> = {}): ContextManifest => ({
  planSha256: hash('a'),
  specificationSha256: hash('b'),
  architectureSha256: hash('c'),
  launchPreparation: false,
  perFileLimit: 12000,
  totalBudget: 14000,
  categories: ['Objective', 'ApprovedSpecification', 'ApprovedPlan'],
  sourceFiles: [
    { sha256: hash('d'), originalCharacters: 5000, includedCharacters: 5000, reason: 'Complete' },
  ],
  ...over,
});

const lease = (over: Partial<Lease> = {}): Lease =>
  ({
    modelDigest: 'sha256:7d3a91c2',
    responseSha256: hash('e'),
    ...over,
  }) as unknown as Lease;

const find = (facts: Fact[], name: string): Fact => {
  const fact = facts.find((f) => f.name === name);
  assert.ok(fact, 'no fact named ' + name);
  return fact;
};

test('an exact token count is shown only where the provider counted it', () => {
  const counted = tokenFacts(provider());
  assert.equal(find(counted, 'Input tokens').status, 'OBSERVED');
  assert.equal(find(counted, 'Input tokens').value, '8,240');
  assert.match(find(counted, 'Input tokens').note ?? '', /Exact/);
  assert.equal(find(counted, 'Output tokens').value, '1,180');

  // A round the provider did not count reports nothing, rather than a number worked out
  // from characters and presented as if it were a token count.
  const uncounted = tokenFacts(provider({ completion: null }));
  for (const name of ['Input tokens', 'Output tokens']) {
    assert.equal(find(uncounted, name).status, 'UNAVAILABLE');
    assert.equal(find(uncounted, name).value, null);
  }
});

test('a character count keeps its own name and is never called a token count', () => {
  const facts = tokenFacts(provider());
  const characters = find(facts, 'Request characters');
  assert.equal(characters.value, '6,000');
  assert.match(characters.note ?? '', /not a token count/i);
  // No fact anywhere may name characters and tokens as if they were the same thing.
  for (const fact of facts) assert.ok(!/character/i.test(fact.name) || !/token/i.test(fact.name));
});

test('the model context window is reported as unavailable, not as the host constant', () => {
  const window = find(tokenFacts(provider()), 'Model context window');
  assert.equal(window.status, 'UNAVAILABLE');
  assert.equal(window.value, null);
});

test('truncation is read from the manifest, with the reason for each cut', () => {
  const whole = contextFacts(manifest());
  assert.equal(find(whole, 'Truncated material').value, 'None');

  const cut = contextFacts(
    manifest({
      sourceFiles: [
        {
          sha256: hash('d'),
          originalCharacters: 16000,
          includedCharacters: 12000,
          reason: 'PerFileLimit',
        },
      ],
    }),
  );
  const truncated = find(cut, 'Truncated material');
  assert.equal(truncated.status, 'OBSERVED');
  assert.equal(truncated.value, '1 file cut');
  assert.match(truncated.note ?? '', /per-file limit/);
  // The budget is counted in characters and says so.
  assert.match(find(cut, 'Characters included').note ?? '', /not tokens/i);
  assert.equal(find(cut, 'Characters included').status, 'DERIVED');
});

test('retrieval is reported as unused when no passage was retrieved', () => {
  const none = retrievalFacts(manifest());
  assert.equal(find(none, 'Retrieved passages').status, 'NOT APPLICABLE');
  assert.equal(find(none, 'Retrieved passages').value, 'Not used');

  const used = retrievalFacts(
    manifest({
      categories: ['Objective', 'KnowledgeReference', 'KnowledgeReference', 'KnowledgeQuestion'],
    }),
  );
  assert.equal(find(used, 'Retrieved passages').status, 'OBSERVED');
  assert.equal(find(used, 'Retrieved passages').value, '2');
  // Similarity belongs to the search that produced it; it is not restated here.
  assert.equal(find(used, 'Relevance scores').status, 'UNAVAILABLE');
});

test('attention is never fabricated, and the selection proxy says it is a proxy', () => {
  const facts = selectionFacts(manifest());
  assert.equal(find(facts, 'Internal attention weights').status, 'UNAVAILABLE');
  assert.equal(find(facts, 'Internal attention weights').value, null);
  const proxy = find(facts, 'Context selection');
  assert.equal(proxy.status, 'DERIVED');
  assert.match(proxy.note ?? '', /not a measure of what the model attended to/i);
});

test('generation settings the browser cannot see are unavailable, not assumed', () => {
  const facts = generationFacts(provider());
  for (const name of ['Temperature', 'Maximum output']) {
    assert.equal(find(facts, name).status, 'UNAVAILABLE');
    assert.equal(find(facts, name).value, null);
  }
  assert.equal(find(generationFacts(provider()), 'Streaming').status, 'UNAVAILABLE');
  const streamed = generationFacts(
    provider({ wire: { streaming: true, bytes: 900, frames: 12, answerCharacters: 400 } }),
  );
  assert.equal(find(streamed, 'Streaming').status, 'OBSERVED');
  assert.equal(find(streamed, 'Streaming').value, 'Streamed');
});

test('fine-tuning, distillation and quantization are labelled, never inferred', () => {
  const facts = modelFacts(event(), lease());
  assert.equal(find(facts, 'Fine-tuning').status, 'NOT APPLICABLE');
  assert.equal(find(facts, 'Distillation').status, 'UNAVAILABLE');
  const quantization = find(facts, 'Quantization');
  assert.equal(quantization.status, 'UNAVAILABLE');
  assert.equal(quantization.value, null);
  assert.match(quantization.note ?? '', /not inferred from the model name/i);
  // The digest is a real recorded fact and is shown as one.
  assert.equal(find(facts, 'Model digest').status, 'OBSERVED');
  assert.equal(find(modelFacts(event(), undefined), 'Model digest').status, 'UNAVAILABLE');
});

test('timing shows what the provider reported, and queue wait is not among it', () => {
  const facts = timingFacts(provider());
  assert.equal(find(facts, 'Total duration').value, '41.8 sec');
  assert.equal(find(facts, 'Model load').value, '2.4 sec');
  assert.equal(find(facts, 'Queue wait').status, 'UNAVAILABLE');
  assert.equal(find(facts, 'Queue wait').value, null);
});

test('grounding is review and evidence, never a confidence score', () => {
  const facts = groundingFacts(lease());
  assert.equal(find(facts, 'Model confidence').status, 'UNAVAILABLE');
  assert.equal(find(facts, 'Model confidence').value, null);
  assert.equal(find(facts, 'Claim grounding').status, 'REQUIRES VERIFICATION');
  assert.equal(find(facts, 'Behavioural verification').status, 'NOT APPLICABLE');
});

test('every observed fact carries a value, and every unavailable fact carries none', () => {
  const sections = inferenceRound(event(), provider(), manifest(), lease());
  assert.ok(sections.length >= 8);
  for (const section of sections)
    for (const fact of section.facts) {
      if (fact.status === 'OBSERVED' || fact.status === 'DERIVED')
        assert.ok(
          fact.value !== null && fact.value !== '',
          section.title + ' / ' + fact.name + ' claims to be known but shows nothing',
        );
      if (fact.status === 'UNAVAILABLE')
        assert.equal(
          fact.value,
          null,
          section.title + ' / ' + fact.name + ' is unavailable but shows a value',
        );
    }
});

test('a round with no provider or manifest reports unavailable throughout, and invents nothing', () => {
  for (const section of inferenceRound(event(null), null, null, undefined))
    for (const fact of section.facts)
      assert.ok(
        ['UNAVAILABLE', 'NOT APPLICABLE', 'REQUIRES VERIFICATION'].includes(fact.status),
        section.title + ' / ' + fact.name + ' claimed ' + fact.status + ' with nothing recorded',
      );
});
