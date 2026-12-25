import { FlowCanvas, FlowSummary } from './FlowCanvas.tsx';
import { teamFlow } from './pageFlows.ts';
import { useFloor } from './FloorWorkspace.tsx';
import { useProjectDisplay } from './scope.tsx';
import { readAssignments, readRun } from './Engineering.tsx';
import { readTeam } from './TeamPanel.tsx';

/** What the Product Owner has delegated, drawn as the hub and its spokes.
 *
 * It reads the same saved run, assignment messages and role models the Engineering Floor
 * reads, through the same cached readback, and derives every node from them. */
export function TeamFlowPanel() {
  const { selection, select } = useFloor();
  const run = useProjectDisplay('latest-run', readRun);
  const messages = useProjectDisplay('engineering-messages:0', readAssignments, !!run.value);
  const team = useProjectDisplay('team', readTeam);
  const readable = !run.error && !messages.error;
  const model = (role: string) =>
    team.value?.find((entry) => entry.role === role)?.model ?? 'model unavailable';
  const flow = teamFlow(run.value ?? null, messages.value ?? [], model, readable);
  return (
    <>
      <FlowCanvas
        flow={flow}
        label="Delegation flow"
        selectedId={selection?.kind === 'flow' ? selection.node.id : null}
        onSelect={(node) => select({ kind: 'flow', node, page: 'Team' })}
        footer="Every assignment runs through the Product Owner. No role is given work by another."
      />
      <FlowSummary flow={flow} label="Delegation flow" />
    </>
  );
}
