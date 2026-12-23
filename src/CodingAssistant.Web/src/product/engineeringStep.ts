import type { JourneyState } from './journeyModel.ts';
import type { Plan } from './planningModel.ts';
import { boundRun, resumable, runDiagnosis, type Run } from './engineeringModel.ts';

// What the Engineering page asks from the owner. It only describes saved evidence and admits nothing.
export type EngineeringTarget =
  'plan' | 'team' | 'start' | 'again' | 'running' | 'resume' | 'session' | 'quality' | 'refresh';
export type EngineeringStep = {
  target: EngineeringTarget | null;
  title: string;
  body: string;
  /** The exact saved outcome, when a run stopped. */
  why?: string;
};
const files = (run: Run) => run.files.length + (run.files.length === 1 ? ' file' : ' files');
export const written = (run: Run) => run.tasks.filter((t) => t.state === 'Completed').length;

export function engineeringStep(
  journey: JourneyState,
  run: Run | null,
  plan: Plan | null,
  approved: boolean,
  coordinationOwned: boolean,
): EngineeringStep {
  const repair = !!run && /repair/i.test(run.run.phase);
  if (run?.run.state === 'Running')
    return repair
      ? {
          target: 'quality',
          title: 'The Software Engineer is repairing the code',
          body: 'You can follow the repair under Quality & Delivery.',
        }
      : {
          target: 'running',
          title: 'The Software Engineer is writing the code',
          body: 'You do not have to do anything now. This page updates by itself.',
        };
  if (coordinationOwned)
    return {
      target: 'team',
      title: 'The team is working on its own',
      body: 'You approved that under Team. As long as that approval is active, it decides what happens here. You can stop it there.',
    };
  if (journey.status === 'waiting')
    return { target: null, title: 'Reading the saved project', body: 'One moment.' };
  if (journey.status === 'uncertain')
    return { target: 'refresh', title: 'Refresh the saved state', body: journey.reason };
  if (journey.action === 'inspect-collaboration')
    return {
      target: 'session',
      title:
        journey.status === 'stopped'
          ? 'A restart interrupted the talk with the Technical Lead'
          : 'A talk with the Technical Lead is still open',
      body: 'You do not need it for the reviews. Close it and go on. Everything that was said stays saved.',
    };
  if (!approved)
    return {
      target: 'plan',
      title: 'The plan comes first',
      body: 'The Software Engineer can only write code for a plan that you approved.',
    };
  if (!run)
    return {
      target: 'start',
      title: 'Write the code?',
      body: 'Your plan is approved. The Software Engineer now writes the code for it, one task at a time. The code is only saved. Nothing is run.',
    };
  if (!boundRun(run, plan))
    return {
      target: 'again',
      title: 'Write the code for the new plan?',
      body: 'The code you have was written for another plan. It stays saved.',
    };
  if (run.run.state !== 'Generated') {
    const why = runDiagnosis(run);
    const reason = why ? { why: why.title + ' ' + why.summary } : {};
    if (repair)
      return {
        target: 'quality',
        title: 'The repair stopped',
        body: 'Quality & Delivery shows what happened and what you can do.',
        ...reason,
      };
    if (resumable(run, plan))
      return {
        target: 'resume',
        title: 'Writing stopped. Go on where it stopped?',
        body: `${written(run)} of ${run.tasks.length} tasks are written and saved. The Software Engineer goes on with the next one.`,
        ...reason,
      };
    return {
      target: 'again',
      title: 'Writing stopped. Start again?',
      body: 'There is no finished task to go on from, so the Software Engineer starts with the first task.',
      ...reason,
    };
  }
  return {
    target: 'quality',
    title: 'The code is written',
    body: `${files(run)} saved. The code has only been written, not run or tested. The reviews and repairs are under Quality & Delivery.`,
  };
}

const states: Record<string, string> = {
  Pending: 'Not started',
  Running: 'Writing now',
  Completed: 'Written',
  Failed: 'Failed',
  Interrupted: 'Stopped',
};
export const taskState = (state: string) => states[state] ?? state;
