import { useMemo, useState } from 'react';
import { useProjectScope } from './scope';
import { scopedCapabilityTransport } from './capabilityTransport';
import { capabilityOutcomeReader } from './capabilityOutcome';
import { ProjectKnowledge } from '../knowledge/Knowledge';
import { ProjectCapabilities } from '../capabilities/Capabilities';
import type { RoleOperation, SearchResult } from '../knowledge/knowledgeApi';
import { FlowCanvas, FlowSummary } from './FlowCanvas.tsx';
import {
  capabilityFlow,
  knowledgeFlow,
  type CapabilityGrant,
  type KnowledgeSearch,
} from './pageFlows.ts';
import { useFloor } from './FloorWorkspace.tsx';
export function EmbeddedCapability({
  kind,
  role,
  onBusy,
  onMcp,
}: {
  kind: 'knowledge' | 'mcp';
  role?: RoleOperation;
  onBusy: (busy: boolean) => void;
  onMcp?: () => void;
}) {
  const { client, projectId, claimMutation, invalidate, ledger, mutationState } = useProjectScope();
  const transport = useMemo(
    () => scopedCapabilityTransport(client, projectId, kind),
    [client, projectId, kind],
  );
  const claimOperation = (operation: string, body: object) => {
    const readback = capabilityOutcomeReader(client, projectId, kind, transport, operation, body);
    const claim = ledger.begin(projectId, readback);
    return claim ? { readback, settle: claim.settle } : null;
  };
  const boundary = {
    project: projectId,
    transport,
    claim: claimMutation,
    claimOperation,
    mutationBlocked: mutationState !== 'idle',
    onBusy,
    onChanged: invalidate,
  };
  // What the page below has told us about its own saved state. Nothing is read here, and
  // nothing is drawn until the page has said something: a canvas that has not been told
  // anything yet must not claim there is nothing to tell.
  const [retrieval, setRetrieval] = useState<{
    result: SearchResult | null;
    readable: boolean;
  } | null>(null);
  const [grants, setGrants] = useState<{
    rows: readonly CapabilityGrant[];
    readable: boolean;
  } | null>(null);
  const { selection, select } = useFloor();
  const told = kind === 'knowledge' ? true : grants !== null;
  const flow =
    kind === 'knowledge'
      ? knowledgeFlow(
          (retrieval?.result ?? null) as KnowledgeSearch | null,
          retrieval?.readable ?? true,
        )
      : capabilityFlow(grants?.rows ?? [], grants?.readable ?? false);
  const label = kind === 'knowledge' ? 'Retrieval flow' : 'Capability grant flow';
  const page = kind === 'knowledge' ? 'Knowledge' : 'Capabilities';
  return (
    <section>
      <h2>{kind === 'knowledge' ? 'Agent Knowledge' : 'Agent capabilities — MCP fixture'}</h2>
      {told && (
        <FlowCanvas
          flow={flow}
          label={label}
          selectedId={selection?.kind === 'flow' ? selection.node.id : null}
          onSelect={(node) => select({ kind: 'flow', node, page })}
          footer={
            kind === 'knowledge'
              ? 'Similarity and offsets are the host\u2019s own record of the search.'
              : 'A grant is your approval of one tool for one role. Execution stays disabled.'
          }
        />
      )}
      {told && <FlowSummary flow={flow} label={label} />}
      {kind === 'knowledge' ? (
        <ProjectKnowledge
          {...boundary}
          initialRole={role}
          onMcp={onMcp}
          onRetrieval={(result, readable) => setRetrieval({ result, readable })}
        />
      ) : (
        <ProjectCapabilities
          {...boundary}
          onGrants={(rows, readable) => setGrants({ rows, readable })}
        />
      )}
    </section>
  );
}
