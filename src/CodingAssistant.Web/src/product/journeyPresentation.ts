import type { Destination } from './model.ts';
import type { JourneyAction, JourneyState, JourneyStage, JourneyStatus } from './journeyModel.ts';

export const stageTitle: Record<JourneyStage, string> = {
  discovery: 'Discovery',
  requirements: 'Requirements',
  architecture: 'Architecture',
  plan: 'Implementation plan',
  implementation: 'Source generation',
  review: 'Independent review',
  recovery: 'Repair and recovery',
  delivery: 'Source and delivery evidence',
};
export const statusTitle: Record<JourneyStatus, string> = {
  waiting: 'Reading or waiting',
  uncertain: 'Needs reconciliation',
  blocked: 'Blocked',
  ready: 'Ready for next step',
  'owner-action': 'Your decision',
  running: 'Work in progress',
  stopped: 'Stopped',
  failed: 'Failed',
  queued: 'Queued',
  'source-only-complete': 'Source-only complete',
};
const actions: Record<JourneyAction, string> = {
  refresh: 'Refresh saved state',
  'begin-discovery': 'Begin discovery',
  'answer-question': 'Answer the current question',
  'draft-specification': 'Draft requirements',
  'approve-specification': 'Approve the exact saved requirements',
  'request-architecture': 'Request the architecture recommendation',
  'review-architecture': 'Review the recommended choice',
  'generate-plan': 'Generate the implementation plan',
  'approve-plan': 'Approve the exact implementation plan',
  'start-source': 'Authorize source-only engineering',
  'resume-source': 'Review source resume',
  'inspect-run': 'Inspect the saved run',
  'start-lead-review': 'Review Lead review admission',
  'start-qa-review': 'Review QA review admission',
  'inspect-review': 'Inspect the saved review',
  'inspect-recovery': 'Inspect repair and recovery',
  'inspect-delivery': 'Inspect source and remaining gates',
  'review-triage': 'Review finding classifications',
  'review-repair': 'Review bounded repair',
  'review-recheck': 'Review exact independent recheck admission',
  'inspect-collaboration': 'Inspect the saved collaboration session',
  'prepare-finding-proposal': 'Review findings and repair proposal',
};
export function nextActionLabel(state: JourneyState) {
  if (!state.action) return null;
  const title = actions[state.action];
  return state.topic
    ? title +
        ' — ' +
        (state.topic === 'technology-stack'
          ? 'technology stack'
          : state.topic === 'architecture-style'
            ? 'architecture style'
            : state.topic)
    : title;
}
export function journeyAnchor(state: JourneyState): string | null {
  if (state.action === 'refresh' || state.destination === 'home' || state.destination === 'journey')
    return null;
  if (state.destination === 'conversation')
    return state.stage === 'requirements' && state.action === 'approve-specification'
      ? 'journey-specification'
      : 'journey-conversation';
  if (state.destination === 'planning')
    return state.topic
      ? 'review-' + state.topic
      : state.stage === 'plan'
        ? 'review-plan'
        : 'review-specification';
  if (state.destination === 'engineering')
    return state.action === 'inspect-collaboration'
      ? 'journey-authorization'
      : 'journey-engineering';
  if (state.destination === 'quality')
    return state.stage === 'recovery'
      ? 'journey-repair'
      : state.stage === 'delivery'
        ? 'journey-delivery'
        : 'journey-reviews';
  return null;
}
// Initial landing is a one-time presentation choice for the explicitly requested
// journey route, never a response to subsequent activity changes.
export function landingDestination(state: JourneyState): Destination | null {
  if (state.status === 'waiting' || state.status === 'uncertain') return null;
  return state.destination;
}
