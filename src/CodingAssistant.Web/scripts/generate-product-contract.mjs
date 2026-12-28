// Dependency-free generator for the approved V9 product operations.
// Input is a real, isolated Host OpenAPI document, never a handwritten DTO substitute.
// Unsupported or missing operation-level schemas fail closed. Open JSON payloads remain unknown.
import { readFileSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { pathToFileURL } from 'node:url';

const PROJECT = '/api/projects/{projectId}';
const PROJECT_FIELDS = ['id', 'title', 'objective', 'createdUtc', 'revision'];
export const operations = [
  {
    method: 'get',
    path: '/api/status',
    id: 'V9Status',
    status: '200',
    responseFields: ['product', 'generation', 'localOnly', 'executionEnabled'],
  },
  {
    method: 'get',
    path: '/api/features',
    id: 'V9Features',
    status: '200',
    responseFields: [
      'knowledgeEnabled',
      'mcpFixtureEnabled',
      'observatoryEnabled',
      'observatoryRoleCoverageEnabled',
      'observatoryProtectedCaptureEnabled',
    ],
  },
  {
    method: 'post',
    path: '/api/local-session',
    id: 'V9LocalSession',
    status: '200',
    responseFields: ['sessionToken', 'lifetimeSeconds'],
  },
  {
    method: 'get',
    path: '/api/projects',
    id: 'V9ListProjects',
    status: '200',
    array: true,
    responseFields: PROJECT_FIELDS,
    query: ['limit'],
  },
  {
    method: 'post',
    path: '/api/projects',
    id: 'V9CreateProject',
    status: '201',
    requestFields: ['requestId', 'title', 'objective'],
    responseFields: PROJECT_FIELDS,
  },
  {
    method: 'get',
    path: PROJECT,
    id: 'V9GetProject',
    status: '200',
    pathParams: ['projectId'],
    responseFields: PROJECT_FIELDS,
  },
  {
    method: 'delete',
    path: PROJECT,
    id: 'V9DeleteProject',
    status: '204',
    pathParams: ['projectId'],
  },
  {
    method: 'post',
    path: PROJECT + '/workflow-reset',
    id: 'V9ResetWorkflow',
    status: '200',
    pathParams: ['projectId'],
    requestFields: ['requestId', 'scope', 'confirmation'],
  },
  {
    method: 'get',
    path: PROJECT + '/activity',
    id: 'V9ProjectActivity',
    status: '200',
    pathParams: ['projectId'],
    query: ['after', 'category', 'limit'],
    responseFields: ['events', 'nextAfter'],
  },
];

const OPTIONAL_PATHS = [
  PROJECT + '/knowledge/sources',
  PROJECT + '/mcp-fixture/grants',
  PROJECT + '/observatory/invocations',
  PROJECT + '/observatory/lineage-rechecks/{jobId}/{leaseId}',
];
const HTTP = new Set(['get', 'post', 'put', 'patch', 'delete', 'head', 'options', 'trace']);
const quote = JSON.stringify;
const compareKeys = (left, right) => (left < right ? -1 : left > right ? 1 : 0);
const keys = (obj) => Object.keys(obj ?? {}).sort(compareKeys);
const fail = (message) => {
  throw new Error(message);
};
const object = (value) => value !== null && typeof value === 'object' && !Array.isArray(value);

function referenceName(ref) {
  const prefix = '#/components/schemas/';
  if (typeof ref !== 'string' || !ref.startsWith(prefix) || ref.slice(prefix.length).includes('/'))
    fail('Unsupported nonlocal schema reference');
  return ref.slice(prefix.length).replace(/~1/g, '/').replace(/~0/g, '~');
}

function resolver(document) {
  const schemas = document.components?.schemas ?? {};
  function lookup(ref) {
    const name = referenceName(ref);
    if (!Object.hasOwn(schemas, name)) fail('Unresolved schema: ' + name);
    return [name, schemas[name]];
  }
  function dereference(schema, seen = new Set()) {
    if (!object(schema)) fail('Missing or nonobject operation schema');
    if (!schema.$ref) return schema;
    const [name, next] = lookup(schema.$ref);
    if (seen.has(name)) fail('Recursive operation root schema: ' + name);
    seen.add(name);
    return dereference(next, seen);
  }
  return { lookup, dereference };
}

function rootProperties(schema, dereference, label, isArray) {
  let value = dereference(schema);
  if (isArray) {
    if (
      !(value.type === 'array' || (Array.isArray(value.type) && value.type.includes('array'))) ||
      !value.items
    )
      fail(label + ': expected array response');
    value = dereference(value.items);
  }
  if (!object(value.properties)) fail(label + ': expected named object properties');
  return value.properties;
}

function checkFields(schema, fields, dereference, label, isArray = false) {
  const props = rootProperties(schema, dereference, label, isArray);
  for (const name of fields) {
    if (!Object.hasOwn(props, name)) fail(label + ': missing field ' + name);
  }
}

function jsonSchema(container, label) {
  const schema = container?.content?.['application/json']?.schema;
  if (!object(schema) || !Object.keys(schema).length)
    fail(label + ': missing concrete JSON schema');
  return schema;
}

function renderFactory(document) {
  const { lookup } = resolver(document);
  const referenced = new Map();
  function render(schema) {
    if (schema === true) return 'unknown';
    if (schema === false) return 'never';
    if (!object(schema)) fail('Invalid nested schema');
    let type;
    if (schema.$ref) {
      const [name, value] = lookup(schema.$ref);
      referenced.set(name, value);
      type = 'ProductSchemas[' + quote(name) + ']';
    } else if (Object.hasOwn(schema, 'const')) {
      if (object(schema.const) || Array.isArray(schema.const)) fail('Unsupported object const');
      type = quote(schema.const);
    } else if (Array.isArray(schema.enum)) {
      if (schema.enum.some((x) => object(x) || Array.isArray(x))) fail('Unsupported object enum');
      type = schema.enum.map(quote).join(' | ') || 'never';
    } else if (schema.oneOf || schema.anyOf || schema.allOf) {
      const values = schema.oneOf ?? schema.anyOf ?? schema.allOf;
      if (!Array.isArray(values) || !values.length) fail('Invalid schema composition');
      type = values.map((x) => '(' + render(x) + ')').join(schema.allOf ? ' & ' : ' | ');
    } else if (Array.isArray(schema.type)) {
      type = schema.type
        .map((value) => '(' + render({ ...schema, type: value, nullable: false }) + ')')
        .join(' | ');
    } else {
      switch (
        schema.type ??
        (schema.properties || schema.additionalProperties !== undefined ? 'object' : undefined)
      ) {
        case 'string':
          type = 'string';
          break;
        case 'integer':
        case 'number':
          type = 'number';
          break;
        case 'boolean':
          type = 'boolean';
          break;
        case 'null':
          type = 'null';
          break;
        case 'array':
          type =
            'ReadonlyArray<' +
            (Object.hasOwn(schema, 'items') ? render(schema.items) : 'unknown') +
            '>';
          break;
        case 'object': {
          const required = new Set(schema.required ?? []);
          const props = keys(schema.properties).map(
            (key) =>
              'readonly ' +
              quote(key) +
              (required.has(key) ? '' : '?') +
              ': ' +
              render(schema.properties[key]) +
              ';',
          );
          if (schema.additionalProperties === true) props.push('readonly [key: string]: unknown;');
          else if (object(schema.additionalProperties)) {
            if (props.length)
              fail('Typed additionalProperties with named properties requires explicit support');
            props.push('readonly [key: string]: ' + render(schema.additionalProperties) + ';');
          }
          type = props.length ? '{ ' + props.join(' ') + ' }' : 'Readonly<Record<string, unknown>>';
          break;
        }
        case undefined:
          // JsonElement and intentionally open JSON are not structurally trusted.
          // An omitted root schema is rejected by jsonSchema/checkFields instead.
          if (
            keys(schema).some(
              (k) =>
                ![
                  'title',
                  'description',
                  'example',
                  'examples',
                  'nullable',
                  'default',
                  'deprecated',
                  'readOnly',
                  'writeOnly',
                ].includes(k),
            )
          )
            fail('Unsupported untyped schema: ' + keys(schema).join(', '));
          type = 'unknown';
          break;
        default:
          fail('Unsupported schema type: ' + schema.type);
      }
    }
    return schema.nullable === true ? '(' + type + ') | null' : type;
  }
  function definitions() {
    const rendered = new Map();
    while (rendered.size < referenced.size) {
      for (const name of [...referenced.keys()].sort(compareKeys)) {
        if (!rendered.has(name)) rendered.set(name, render(referenced.get(name)));
      }
    }
    return [...rendered.keys()]
      .sort(compareKeys)
      .map((name) => '  readonly ' + quote(name) + ': ' + rendered.get(name) + ';')
      .join('\n');
  }
  return { render, definitions };
}

function parameterType(item, operation, expected, where, render, label) {
  const params = new Map();
  for (const p of [...(item.parameters ?? []), ...(operation.parameters ?? [])]) {
    if (p.$ref || !p.name || !p.in) fail(label + ': unsupported parameter declaration');
    if (p.in === where) params.set(p.name, p);
  }
  if ([...params.keys()].sort(compareKeys).join('|') !== [...expected].sort(compareKeys).join('|'))
    fail(label + ': unexpected ' + where + ' parameter set');
  if (!params.size) return 'never';
  return (
    '{ ' +
    [...params.keys()]
      .sort(compareKeys)
      .map((name) => {
        const p = params.get(name);
        if (where === 'path' && p.required !== true) fail(label + ': optional path parameter');
        if (!object(p.schema) || !keys(p.schema).length)
          fail(label + ': missing parameter schema ' + name);
        return 'readonly ' + quote(name) + (p.required ? '' : '?') + ': ' + render(p.schema) + ';';
      })
      .join(' ') +
    ' }'
  );
}

export function generate(document, selected = operations) {
  if (
    typeof document?.openapi !== 'string' ||
    !/^3\.[01]\./.test(document.openapi) ||
    !object(document.paths)
  )
    fail('Expected an OpenAPI 3.0 or 3.1 document');
  const { dereference } = resolver(document);
  const { render, definitions } = renderFactory(document);
  const seen = new Set();
  const rows = [];
  for (const entry of selected) {
    const label = entry.method.toUpperCase() + ' ' + entry.path;
    const item = document.paths[entry.path];
    const operation = item?.[entry.method];
    if (!operation || operation.operationId !== entry.id || seen.has(entry.id))
      fail(label + ': missing or unexpected operation ID');
    seen.add(entry.id);
    const response = operation.responses?.[entry.status];
    if (!response) fail(label + ': missing success response ' + entry.status);
    let body = 'never';
    if (entry.requestFields) {
      const schema = jsonSchema(operation.requestBody, label + ' request');
      checkFields(schema, entry.requestFields, dereference, label + ' request');
      body = render(schema);
    } else if (operation.requestBody) fail(label + ': unexpected request body');
    let result = 'void';
    if (entry.status !== '204') {
      const schema = jsonSchema(response, label + ' response');
      checkFields(
        schema,
        entry.responseFields ?? [],
        dereference,
        label + ' response',
        entry.array,
      );
      result = render(schema);
    } else if (response.content && keys(response.content).length)
      fail(label + ': unexpected no-content response body');
    const path = parameterType(item, operation, entry.pathParams ?? [], 'path', render, label);
    const query = parameterType(item, operation, entry.query ?? [], 'query', render, label);
    rows.push(
      '  readonly ' +
        quote(entry.id) +
        ': { readonly method: ' +
        quote(entry.method.toUpperCase()) +
        '; readonly route: ' +
        quote(entry.path) +
        '; readonly path: ' +
        path +
        '; readonly query: ' +
        query +
        '; readonly body: ' +
        body +
        '; readonly response: ' +
        result +
        '; readonly status: ' +
        entry.status +
        '; };',
    );
  }
  return (
    '// Generated from authenticated isolated Host OpenAPI. Do not edit.\n' +
    '// Schema types are not authorization or runtime validators. Open JSON remains unknown.\n' +
    'export interface ProductSchemas {\n' +
    definitions() +
    '\n}\n\n' +
    'export interface ProductOperations {\n' +
    rows.join('\n') +
    '\n}\n'
  );
}

export function inventory(document) {
  const rows = [];
  for (const path of keys(document.paths)) {
    const item = document.paths[path];
    for (const method of keys(item).filter((x) => HTTP.has(x))) {
      const op = item[method];
      const success = keys(op.responses)
        .filter((x) => /^2\d\d$/.test(x))
        .map((status) => ({
          status,
          contentTypes: keys(op.responses[status].content),
          hasJsonSchema: !!op.responses[status].content?.['application/json']?.schema,
        }));
      rows.push({
        path,
        method: method.toUpperCase(),
        operationId: op.operationId ?? null,
        requestBody: !!op.requestBody,
        requestJsonSchema: !!op.requestBody?.content?.['application/json']?.schema,
        success,
        responseStatuses: keys(op.responses),
      });
    }
  }
  return rows;
}

export function generatePair(core, optional) {
  for (const path of OPTIONAL_PATHS) {
    if (Object.hasOwn(core.paths, path) || !Object.hasOwn(optional.paths, path))
      fail('Feature-conditional route mismatch: ' + path);
  }
  const types = generate(core);
  if (generate(optional) !== types)
    fail('Core generated contract differs with optional workspaces enabled');
  const coreRows = inventory(core),
    optionalRows = inventory(optional);
  return {
    types,
    report: {
      coreOpenApi: core.openapi,
      optionalOpenApi: optional.openapi,
      selectedOperations: operations.map(({ id, method, path, status }) => ({
        id,
        method,
        path,
        status,
      })),
      core: coreRows,
      optional: optionalRows,
      limitation:
        'Protected capture and later product operations require their existing separate contract checks. Unmapped operations are inventory only, not typed or qualified.',
    },
  };
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  const [, , corePath, optionalPath, outputPath, reportPath] = process.argv;
  if (!corePath || !optionalPath || !outputPath || !reportPath)
    fail('Usage: node generate-product-contract.mjs CORE OPTIONAL TYPES REPORT');
  const read = (path) => JSON.parse(readFileSync(path, 'utf8').replace(/^\uFEFF/, ''));
  const { types, report } = generatePair(read(corePath), read(optionalPath));
  writeFileSync(outputPath, types, { encoding: 'utf8', flag: 'wx' });
  writeFileSync(reportPath, JSON.stringify(report, null, 2) + '\n', {
    encoding: 'utf8',
    flag: 'wx',
  });
  console.log('Generated ' + operations.length + ' product operations from both Host schemas.');
}
