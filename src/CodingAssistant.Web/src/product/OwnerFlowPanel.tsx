import { FlowCanvas, FlowSummary } from './FlowCanvas.tsx';
import { ownerFlow, type OwnerDecision, type OwnerPlan } from './pageFlows.ts';
import { useFloor } from './FloorWorkspace.tsx';
import { useProjectDisplay } from './scope';
import { readInterview } from './Conversation';
import { readDecisions, readPlan } from './Planning';

/** The owner's own thread of work: the requirements, the choices made against them, and
 * the plan they produced. It reads the same cached readback the two Product Owner views
 * already read, so moving between them costs nothing further. */
export function OwnerFlowPanel() {
  const { selection, select } = useFloor();
  const interview = useProjectDisplay('interview', readInterview);
  const decisions = useProjectDisplay('decisions', readDecisions);
  const plan = useProjectDisplay('implementation-plan', readPlan);
  const readable = !interview.error && !decisions.error && !plan.error;
  const spec = interview.value?.specification ?? null;
  const flow = ownerFlow(
    spec
      ? {
          version: Number(spec.version),
          status: spec.status,
          sha256: spec.sha256,
          model: spec.model,
          approvedUtc: spec.approvedUtc,
          createdUtc: spec.createdUtc,
        }
      : null,
    ((decisions.value?.decisions ?? []) as OwnerDecision[]) ?? [],
    (plan.value?.plan as OwnerPlan | undefined) ?? null,
    readable,
  );
  return (
    <>
      <FlowCanvas
        flow={flow}
        label="Requirements and plan flow"
        selectedId={selection?.kind === 'flow' ? selection.node.id : null}
        onSelect={(node) => select({ kind: 'flow', node, page: 'Product Owner' })}
        footer="Every approval here is yours. Nothing moves on without one."
      />
      <FlowSummary flow={flow} label="Requirements and plan flow" />
    </>
  );
}
