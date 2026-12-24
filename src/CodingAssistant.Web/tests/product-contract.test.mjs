import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  generate,
  generatePair,
  inventory,
  operations,
} from '../scripts/generate-product-contract.mjs';

const string = { type: 'string' };
const numeric = { type: 'integer', format: 'int32' };
const bool = { type: 'boolean' };
const nullable = { type: ['string', 'null'] };
const schemaRef = (name) => ({ $ref: '#/components/schemas/' + name });
const json = (schema) => ({ content: { 'application/json': { schema } } });
const model = (properties, required = Object.keys(properties)) => ({
  type: 'object',
  properties,
  required,
});

function fixture(enabled = false) {
  // Deliberately synthetic unit fixture. Real Host export is a separate required gate.
  const project = model({
    id: string,
    title: string,
    objective: string,
    createdUtc: string,
    revision: numeric,
  });
  const schemas = {
    Project: project,
    Create: model({ requestId: nullable, title: nullable, objective: nullable }),
    Activity: model({
      events: { type: 'array', items: model({ sequence: numeric, payload: {} }) },
      nextAfter: numeric,
    }),
    Status: model({ product: string, generation: string, localOnly: bool, executionEnabled: bool }),
    Features: model({
      documentationFetchEnabled: bool,
      knowledgeEnabled: bool,
      mcpFixtureEnabled: bool,
      observatoryEnabled: bool,
      observatoryRoleCoverageEnabled: bool,
      observatoryProtectedCaptureEnabled: bool,
    }),
    Session: model({ sessionToken: string, lifetimeSeconds: numeric }),
    ResetWorkflow: model({ requestId: string, scope: string, confirmation: string }),
    ResetResult: model({ reset: bool, scope: nullable }),
  };
  const outputs = {
    V9Status: schemaRef('Status'),
    V9Features: schemaRef('Features'),
    V9LocalSession: schemaRef('Session'),
    V9ListProjects: { type: 'array', items: schemaRef('Project') },
    V9CreateProject: schemaRef('Project'),
    V9GetProject: schemaRef('Project'),
    V9ResetWorkflow: schemaRef('ResetResult'),
    V9ProjectActivity: schemaRef('Activity'),
  };
  const paths = {};
  for (const op of operations) {
    const item = (paths[op.path] ??= {});
    item[op.method] = {
      operationId: op.id,
      parameters: [
        ...(op.pathParams ?? []).map((name) => ({
          name,
          in: 'path',
          required: true,
          schema: string,
        })),
        ...(op.query ?? []).map((name) => ({
          name,
          in: 'query',
          required: false,
          schema: name === 'category' ? nullable : numeric,
        })),
      ],
      responses: {
        [op.status]: op.status === '204' ? { description: 'No Content' } : json(outputs[op.id]),
      },
      ...(op.requestFields
        ? { requestBody: json(schemaRef(op.id === 'V9ResetWorkflow' ? 'ResetWorkflow' : 'Create')) }
        : {}),
    };
  }
  if (enabled)
    for (const suffix of [
      '/knowledge/sources',
      '/mcp-fixture/grants',
      '/observatory/invocations',
      '/observatory/lineage-rechecks/{jobId}/{leaseId}',
    ])
      paths['/api/projects/{projectId}' + suffix] = { get: { responses: { 200: {} } } };
  return { openapi: '3.1.0', paths, components: { schemas } };
}

test('generates deterministic operation and reachable schema types from two documents', () => {
  const core = fixture(),
    optional = fixture(true);
  const { types, report } = generatePair(core, optional);
  assert.equal(types, generate(core));
  assert.equal(report.selectedOperations.length, 9);
  assert.equal(report.optional.length, report.core.length + 4);
  assert.match(types, /"V9CreateProject".*readonly status: 201/);
  assert.match(types, /"V9DeleteProject".*readonly response: void/);
  assert.match(types, /readonly "payload": unknown/);
  assert.match(types, /readonly "requestId": \(string\) \| \(null\)/);
  assert.match(types, /readonly "limit"\?: number/);
  const reordered = fixture();
  reordered.components.schemas = Object.fromEntries(
    Object.entries(reordered.components.schemas).reverse(),
  );
  assert.equal(types, generate(reordered));
});

test('missing concrete response, field, operation ID, reference, or parameter fails closed', () => {
  const mutate = [
    (doc) => delete doc.paths['/api/status'].get.responses['200'].content,
    (doc) => delete doc.components.schemas.Project.properties.objective,
    (doc) => (doc.paths['/api/projects'].post.operationId = 'Wrong'),
    (doc) => delete doc.components.schemas.Create,
    (doc) => (doc.paths['/api/projects'].get.parameters = []),
  ];
  for (const change of mutate) {
    const doc = fixture();
    change(doc);
    assert.throws(() => generate(doc));
  }
});

test('feature availability and core schema drift fail closed', () => {
  assert.throws(() => generatePair(fixture(), fixture()), /Feature-conditional/);
  const optional = fixture(true);
  optional.components.schemas.Project.properties.title = numeric;
  assert.throws(() => generatePair(fixture(), optional), /differs/);
});

test('optional properties, recursive references, and additional properties stay typed', () => {
  const doc = fixture();
  doc.components.schemas.Project.required = ['id'];
  doc.components.schemas.Project.properties.child = schemaRef('Project');
  doc.components.schemas.Project.properties.extra = {
    type: 'object',
    additionalProperties: string,
  };
  const types = generate(doc);
  assert.match(types, /readonly "title"\?: string/);
  assert.match(types, /readonly "child"\?: ProductSchemas\["Project"\]/);
  assert.match(types, /readonly \[key: string\]: string/);
  assert.equal(inventory(doc).length, 9);
});
