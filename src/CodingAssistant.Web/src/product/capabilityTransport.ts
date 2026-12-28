import type { WorkspaceTransport } from '../shared/workspaceBoundary';
import type { ProductClient } from './client';
import type { ProductOperations as O } from './generated/capabilities.generated';
import { validId, safeInteger } from './model.ts';
import { record } from './planningModel.ts';
import { digest, id, flag, rows, nullable, date } from './engineeringModel.ts';

const writes = {
  'sources/preview': 'V9KnowledgeSourcePreview',
  'sources/approve': 'V9KnowledgeApproveSource',
  'sources/revoke-preview': 'V9KnowledgeRevokePreview',
  'sources/revoke': 'V9KnowledgeRevokeSource',
  'index/preview': 'V9KnowledgeIndexPreview',
  index: 'V9KnowledgeIndex',
  'search/preview': 'V9KnowledgeSearchPreview',
  search: 'V9KnowledgeSearch',
  'architecture/preview': 'V9KnowledgeArchitecturePreview',
  'architecture/recommend': 'V9KnowledgeRecommend',
  'requirements/preview': 'V9KnowledgeRequirementsPreview',
  'requirements/draft': 'V9KnowledgeDraft',
  'plan/preview': 'V9KnowledgePlanPreview',
  'plan/generate': 'V9KnowledgePlan',
  'engineering/preview': 'V9KnowledgeEngineeringPreview',
  'engineering/start': 'V9KnowledgeEngineeringStart',
  'lead-review/preview': 'V9KnowledgeLeadPreview',
  'lead-review/start': 'V9KnowledgeLeadStart',
  'qa-review/preview': 'V9KnowledgeQaPreview',
  'qa-review/start': 'V9KnowledgeQaStart',
  'grants/preview': 'V9McpGrantPreview',
  'grants/approve': 'V9McpApprove',
  'grants/revoke-preview': 'V9McpRevokePreview',
  'grants/revoke': 'V9McpRevoke',
  'invocations/preview': 'V9McpInvocationPreview',
  'invocations/run': 'V9McpInvoke',
} as const satisfies Record<string, keyof O>;
type WriteId = (typeof writes)[keyof typeof writes];
const compareStrings = (left: string, right: string) => (left < right ? -1 : left > right ? 1 : 0);
export function scopedCapabilityTransport(
  client: ProductClient,
  project: string,
  kind: 'knowledge' | 'mcp',
): WorkspaceTransport {
  if (!validId(project)) throw Error('Invalid capability project');
  const root = '/api/projects/' + project;
  async function read<T>(path: string, signal: AbortSignal): Promise<T> {
    if (!path.startsWith('/') || path.startsWith('//') || path.includes('#'))
      throw Error('Invalid capability read');
    const url = new URL(path, 'http://localhost'),
      suffix = url.pathname.slice(root.length);
    if (url.origin !== 'http://localhost') throw Error('Invalid read origin');
    let result: unknown;
    if (kind === 'knowledge' && url.pathname === '/api/models' && !url.search)
      result = await client.contextRead('V9LocalModels', project, signal);
    else {
      if (!url.pathname.startsWith(root + '/'))
        throw Error('Cross-project capability read refused');
      if (kind === 'mcp') {
        if (suffix !== '/mcp-fixture/grants' || url.search) throw Error('Unsupported MCP read');
        result = rows(await client.capability('V9McpGrants', project, signal), 1000, (raw) => {
          const g = record(raw);
          id(g.grantId);
          digest(g.approvalSha256);
          digest(g.modelDigest);
          digest(g.schemaSha256);
          date(g.approvedUtc);
          return raw;
        });
      } else if (suffix === '/knowledge/sources' && !url.search) {
        result = rows(
          await client.capability('V9KnowledgeSources', project, signal),
          1000,
          (raw) => {
            const s = record(raw);
            id(s.sourceId);
            digest(s.sourceSha256);
            digest(s.approvalSha256);
            digest(s.modelDigest);
            nullable(s.indexSha256, digest);
            flag(s.authorized);
            return { ...s, version: safeInteger(s.version, 1) };
          },
        );
      } else if (suffix === '/interview' && !url.search)
        result = await client.contextRead('V9Interview', project, signal);
      else if (suffix === '/architecture-decisions' && !url.search)
        result = await client.contextRead('V9ArchitectureDecisions', project, signal);
      else if (suffix === '/architecture-readiness' && !url.search)
        result = await client.contextRead('V9ArchitectureReadiness', project, signal);
      else if (suffix === '/implementation-plan' && !url.search)
        result = await client.contextRead('V9ImplementationPlan', project, signal);
      else if (suffix === '/engineering-runs/latest' && !url.search)
        result = await client.engineering('V9LatestEngineering', project, signal);
      else if (/^\/engineering-runs\/[a-f0-9]{32}\/atlas\/evidence$/.test(suffix) && !url.search)
        result = await client.engineering('V9AtlasEvidence', project, signal, {
          path: { runId: suffix.split('/')[2] },
        });
      else if (/^\/knowledge\/architecture\/usage\/[a-f0-9]{64}$/.test(suffix) && !url.search)
        result = await client.capability('V9KnowledgeUsage', project, signal, {
          path: { proposalSha256: suffix.split('/').at(-1)! },
        });
      else if (
        suffix === '/knowledge/curation/evidence' &&
        [...url.searchParams.keys()].join(',') === 'sequence'
      ) {
        const sequence = safeInteger(url.searchParams.get('sequence'), 1);
        const row = await client.capability('V9KnowledgeCurationEvidence', project, signal, {
          query: { sequence },
        });
        if (safeInteger(row.sequence, 1) !== sequence) throw Error('Wrong curation evidence');
        result = { ...row, sequence };
      } else if (
        suffix === '/activity' &&
        url.searchParams.get('category') === 'Team' &&
        url.searchParams.get('limit') === '200' &&
        [...url.searchParams.keys()].sort(compareStrings).join(',') === 'after,category,limit'
      ) {
        const after = safeInteger(url.searchParams.get('after'));
        result = await client.contextRead('V9ProjectActivity', project, signal, {
          after,
          category: 'Team',
          limit: 200,
        });
      } else throw Error('Unsupported Knowledge read');
    }
    return result as T;
  }
  async function write<T>(
    target: string,
    path: string,
    body: object,
    signal: AbortSignal,
  ): Promise<T> {
    if (target !== project || !Object.hasOwn(writes, path))
      throw Error('Invalid capability operation');
    const operation = writes[path as keyof typeof writes];
    if ((kind === 'knowledge') !== operation.startsWith('V9Knowledge'))
      throw Error('Wrong capability scope');
    const roleJob =
      operation === 'V9KnowledgeEngineeringPreview' ||
      operation === 'V9KnowledgeEngineeringStart' ||
      operation === 'V9KnowledgeLeadPreview' ||
      operation === 'V9KnowledgeLeadStart' ||
      operation === 'V9KnowledgeQaPreview' ||
      operation === 'V9KnowledgeQaStart';
    const normalized: Record<string, unknown> = roleJob
      ? { ...body }
      : { confirmation: null, ...body };
    if (operation === 'V9KnowledgeSourcePreview') normalized.modelDigest = null;
    if (new TextEncoder().encode(JSON.stringify(normalized)).length > 16 * 1024)
      throw Error('Request exceeds local API limit');
    // The existing shared form constructs the preview/confirmation body. The
    // generated union is the transport contract; the Host revalidates every
    // identity, digest, permission, source and model binding at admission.
    return (await client.capability(operation, project, signal, {
      body: normalized as O[WriteId]['body'],
    })) as T;
  }
  return { read, write };
}
