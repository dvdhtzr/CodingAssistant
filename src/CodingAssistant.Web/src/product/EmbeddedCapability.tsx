import { useMemo } from 'react';
import { useProjectScope } from './scope';
import { scopedCapabilityTransport } from './capabilityTransport';
import { capabilityOutcomeReader } from './capabilityOutcome';
import { ProjectKnowledge } from '../knowledge/Knowledge';
import { ProjectCapabilities } from '../capabilities/Capabilities';
import type { RoleOperation } from '../knowledge/knowledgeApi';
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
  return (
    <section>
      <h2>{kind === 'knowledge' ? 'Agent Knowledge' : 'Agent capabilities — MCP fixture'}</h2>
      {kind === 'knowledge' ? (
        <ProjectKnowledge {...boundary} initialRole={role} onMcp={onMcp} />
      ) : (
        <ProjectCapabilities {...boundary} />
      )}
    </section>
  );
}
