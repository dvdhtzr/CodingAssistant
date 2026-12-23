import type { Destination } from './model.ts';
import type { JourneyAction, JourneyState, JourneyStage, JourneyStatus } from './journeyModel.ts';
import type { Step } from './NextStep';

export const stageTitle: Record<JourneyStage, string> = {
  discovery: 'Questions',
  requirements: 'Requirements',
  architecture: 'Choices',
  plan: 'Plan',
  implementation: 'Writing the code',
  review: 'Reviews',
  recovery: 'Repair',
  delivery: 'Reviewed code',
};
export const statusTitle: Record<JourneyStatus, string> = {
  waiting: 'Reading or waiting',
  uncertain: 'Needs a refresh',
  blocked: 'Needs your attention',
  ready: 'Ready for the next step',
  'owner-action': 'Your decision',
  running: 'Work in progress',
  stopped: 'Stopped',
  failed: 'Failed',
  queued: 'Waiting to start',
  'source-only-complete': 'Finished',
};
/** Each step as the owner reads it: what to do, and what it means. */
const actions: Record<JourneyAction, readonly [title: string, body: string]> = {
  refresh: ['Refresh the saved state', ''],
  'begin-discovery': [
    'Start with a few questions',
    'The Product Owner asks what you want to build. You answer in your own words.',
  ],
  'answer-question': [
    'Answer the Product Owner',
    'There is a question about what you want to build.',
  ],
  'draft-specification': [
    'Let the requirements be written',
    'The Product Owner knows enough to write down what will be built.',
  ],
  'approve-specification': [
    'Read and approve the requirements',
    'They say what will be built. Nothing starts until you approve them.',
  ],
  'request-architecture': [
    'Ask for a recommendation',
    'The Solution Architect recommends how to build it. You choose.',
  ],
  'review-architecture': [
    'Choose how it is built',
    'The Solution Architect made a recommendation. You decide.',
  ],
  'generate-plan': [
    'Let the plan be written',
    'The Technical Lead divides the work into small tasks.',
  ],
  'approve-plan': [
    'Read and approve the plan',
    'It lists the tasks and how each one will be checked.',
  ],
  'start-source': [
    'Let the code be written',
    'Your plan is approved. The Software Engineer can start when you say so.',
  ],
  'resume-source': [
    'Go on with writing the code',
    'Writing stopped. The finished tasks are saved.',
  ],
  'inspect-run': ['See why writing stopped', 'The Engineering page shows what you can do now.'],
  'start-lead-review': [
    'Start the Lead review',
    'The code is written. The Lead Software Engineer reads it and looks for mistakes.',
  ],
  'start-qa-review': [
    'Start the QA review',
    'The QA Engineer checks the code against your requirements.',
  ],
  'inspect-review': ['See why the review stopped', 'You can start it again from there.'],
  'inspect-recovery': ['See how the repair ended', 'The page shows what you can do now.'],
  'inspect-delivery': [
    'Look at the finished code',
    'The code is written and reviewed. It has not been run or tested.',
  ],
  'review-triage': [
    'Decide which findings to fix',
    'The reviews found something. You say what should be fixed.',
  ],
  'review-repair': [
    'Approve the repair',
    'Your decisions are saved. The Software Engineer can fix the code when you approve.',
  ],
  'review-recheck': ['Check the repair', 'The repaired code is saved. It can be checked now.'],
  'inspect-collaboration': [
    'Close the open talk with the Technical Lead',
    'It is not needed for the reviews.',
  ],
  'prepare-finding-proposal': [
    'Decide which findings to fix',
    'The reviews found something. You say what should be fixed.',
  ],
};
export const topicTitle = (topic: string) =>
  topic === 'technology-stack'
    ? 'Technology'
    : topic === 'architecture-style'
      ? 'Structure'
      : topic;
export function nextActionLabel(state: JourneyState) {
  if (!state.action) return null;
  const [title] = actions[state.action];
  return state.topic ? title + ' · ' + topicTitle(state.topic) : title;
}
export type OverviewStep = {
  title: string;
  body: string;
  /** What the saved state says, when something is wrong. */
  why?: string;
  target: 'step' | 'refresh' | 'team' | 'inspect' | null;
};
export function overviewStep(state: JourneyState): OverviewStep {
  if (state.action === 'refresh' || state.status === 'uncertain')
    return { title: 'Refresh the saved state', body: state.reason, target: 'refresh' };
  if (state.action) {
    const [, body] = actions[state.action];
    return {
      title: nextActionLabel(state)!,
      body: state.round ? state.round + ' ' + body : body,
      ...(['blocked', 'failed', 'stopped'].includes(state.status) ? { why: state.reason } : {}),
      target: 'step',
    };
  }
  // Only a coordination approval makes the owner the one who acts without a named action.
  if (state.status === 'owner-action')
    return { title: 'Decide how the team works', body: state.reason, target: 'team' };
  if (state.status === 'running' || state.status === 'queued')
    return {
      title:
        state.role.includes('/') || state.role === 'Engineering team'
          ? 'The team is working'
          : 'The ' + state.role + (state.status === 'queued' ? ' starts soon' : ' is working'),
      body: 'You do not have to do anything now. This page updates by itself.',
      target: state.destination === 'home' ? null : 'inspect',
    };
  return {
    title: 'Reading the saved project',
    body: state.reason,
    target: null,
  };
}
const phases: readonly (readonly [string, readonly JourneyStage[]])[] = [
  ['Requirements', ['discovery', 'requirements']],
  ['Choices and plan', ['architecture', 'plan']],
  ['Code', ['implementation']],
  ['Review and repair', ['review', 'recovery', 'delivery']],
];
/** The whole project in four phases. Without a proven stage no phase is marked. */
export function projectSteps(state: JourneyState): Step[] {
  const known = state.destination !== 'home' && state.status !== 'uncertain';
  const now = known ? phases.findIndex(([, stages]) => stages.includes(state.stage)) : -1;
  return phases.map(([name], i) => ({
    name,
    state:
      state.status === 'source-only-complete' || i < now ? 'Finished' : i === now ? 'Now' : 'Later',
  }));
}
export function journeyAnchor(state: JourneyState): string | null {
  if (state.action === 'refresh' || state.destination === 'home' || state.destination === 'journey')
    return null;
  if (state.destination === 'conversation') return 'journey-conversation';
  if (state.destination === 'planning')
    return state.topic
      ? 'review-' + state.topic
      : state.stage === 'plan'
        ? 'review-plan'
        : 'review-specification';
  // These pages put the step, and its other options, at the top.
  if (state.destination === 'engineering') return 'journey-engineering';
  if (state.destination === 'quality') return 'journey-quality';
  return null;
}
// Initial landing is a one-time presentation choice for the explicitly requested
// journey route, never a response to subsequent activity changes.
export function landingDestination(state: JourneyState): Destination | null {
  if (state.status === 'waiting' || state.status === 'uncertain') return null;
  return state.destination;
}
