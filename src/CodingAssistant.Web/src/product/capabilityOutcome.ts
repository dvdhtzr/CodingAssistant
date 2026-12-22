import type { ProductClient } from './client';
import type { WorkspaceTransport } from '../shared/workspaceBoundary';
import type { OutcomeReader } from './mutationLedger';
import { id } from './engineeringModel';
import { record } from './planningModel';
import { readRun } from './Engineering';
import { readDelivery, readLead, readQa } from './Quality';
import { readTeam } from './TeamPanel';

// The readback is selected from a fixed allowlist for the confirmed operation.
// Retain only its project and public identity, never source text, queries,
// confirmation bodies or a callback that could replay a mutation.
export function capabilityOutcomeReader(
  client: ProductClient,
  project: string,
  kind: 'knowledge' | 'mcp',
  transport: WorkspaceTransport,
  operation: string,
  body: object,
): OutcomeReader {
  const root = '/api/projects/' + project;
  if (kind === 'mcp') {
    if (!['grants/approve', 'grants/revoke', 'invocations/run'].includes(operation))
      throw Error('Unsupported MCP outcome read');
    const grantId = id(record(body).grantId);
    const invocationId = operation === 'invocations/run' ? id(record(body).invocationId) : null;
    return async (signal) => {
      const grants = await transport.read<unknown[]>(root + '/mcp-fixture/grants', signal);
      // Absence is a possible outcome of a refused approval; never replay it.
      const matches = grants.map(record).filter((g) => g.grantId === grantId);
      if (matches.length > 1) throw Error('Ambiguous grant readback');
      const grant = matches[0];
      if (invocationId && grant?.invocationId != null && grant.invocationId !== invocationId)
        throw Error('Saved invocation differs from the confirmed operation');
      return grant ?? null;
    };
  }
  switch (operation) {
    case 'sources/approve':
    case 'sources/revoke':
    case 'index': {
      const sourceId = id(record(body).sourceId);
      return async (signal) => {
        const sources = await transport.read<unknown[]>(root + '/knowledge/sources', signal);
        const matches = sources.map(record).filter((s) => s.sourceId === sourceId);
        if (matches.length > 1) throw Error('Ambiguous source readback');
        return matches[0] ?? null;
      };
    }
    case 'requirements/draft':
      return (signal) => client.interview(project, signal);
    case 'architecture/recommend': {
      const topic = record(body).topic;
      if (typeof topic !== 'string' || !/^([a-z][a-z0-9]*)(-[a-z0-9]+)*$/.test(topic))
        throw Error('Invalid decision topic');
      return async (signal) =>
        (await client.decisions(project, signal)).decisions.filter((d) => d.topic === topic);
    }
    case 'plan/generate':
      return (signal) => client.plan(project, signal);
    case 'engineering/start':
      return (signal) =>
        Promise.all([readRun(client, project, signal), readDelivery(client, project, signal)]);
    case 'lead-review/start':
      return (signal) =>
        Promise.all([readLead(client, project, signal), readDelivery(client, project, signal)]);
    case 'qa-review/start':
      return (signal) =>
        Promise.all([readQa(client, project, signal), readDelivery(client, project, signal)]);
    case 'search':
      return (signal) => readTeam(client, project, signal);
    default:
      throw Error('Unsupported Knowledge outcome read');
  }
}
