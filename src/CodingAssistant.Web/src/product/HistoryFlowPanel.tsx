import { FlowCanvas, FlowSummary } from './FlowCanvas.tsx';
import { historyFlow } from './pageFlows.ts';
import { useFloor } from './FloorWorkspace.tsx';
import type { ActivityState } from './activity.ts';

/** The newest saved events, grouped by who recorded them.
 *
 * It draws the feed the page already holds and reads nothing of its own, so it shows the
 * same events as the list below it and the session log at the foot. */
export function HistoryFlowPanel({ activity }: { activity: ActivityState }) {
  const { selection, select } = useFloor();
  const readable = activity.status !== 'Connecting';
  const flow = historyFlow(activity.feed.events, readable);
  return (
    <>
      <FlowCanvas
        flow={flow}
        label="Event topology"
        selectedId={selection?.kind === 'flow' ? selection.node.id : null}
        onSelect={(node) => select({ kind: 'flow', node, page: 'History' })}
        footer="The newest saved events. An edge is drawn only where an event recorded a recipient."
      />
      <FlowSummary flow={flow} label="Event topology" />
    </>
  );
}
