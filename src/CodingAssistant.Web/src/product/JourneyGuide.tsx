import type { JourneyState } from './journeyModel';
import type { ActivityState } from './activity';
import { StepCard, Steps, type Option } from './NextStep';
import { journeyAnchor, overviewStep, projectSteps } from './journeyPresentation';

/** The Overview: where the project is, and the one thing to do next. */
export function JourneyGuide({
  state,
  activity,
  reload,
  continueTo,
  onFloor,
  onTeam,
  onHistory,
  uncertain,
  reconciling,
  reconcile,
  error,
}: {
  state: JourneyState;
  activity: ActivityState;
  reload: () => void;
  continueTo: (state: JourneyState) => void;
  onFloor: () => void;
  onTeam: () => void;
  onHistory: () => void;
  uncertain: boolean;
  reconciling: boolean;
  reconcile: () => void;
  error: string;
}) {
  const step = overviewStep(state);
  const unconfirmed = uncertain || reconciling;
  const options: Option[] = unconfirmed
    ? []
    : [
        {
          label: 'Watch the team at work',
          note: 'Opens the Engineering Floor.',
          run: onFloor,
        },
        { label: 'See what happened so far', note: 'Opens the History.', run: onHistory },
      ];
  return (
    <section className="quality" aria-label="Guided engineering journey">
      <Steps steps={projectSteps(state)} />
      {error && (
        <p role="alert" className="error">
          {error}
        </p>
      )}
      <StepCard
        title={unconfirmed ? 'Check what happened to your last click' : step.title}
        body={
          unconfirmed
            ? 'The answer to it did not arrive. This reads what was saved. It does not repeat the click.'
            : step.body
        }
        options={options}
      >
        {!unconfirmed && step.why && (
          <p className="flow-advice" role="status">
            {step.why}
          </p>
        )}
        {unconfirmed ? (
          <button className="primary" disabled={reconciling} onClick={reconcile}>
            Check it
          </button>
        ) : step.target === 'refresh' ? (
          <button className="primary" onClick={reload}>
            Refresh
          </button>
        ) : step.target === 'team' ? (
          <button className="primary" onClick={onTeam}>
            Go to Team
          </button>
        ) : step.target && journeyAnchor(state) ? (
          <button className="primary" onClick={() => continueTo(state)}>
            {step.target === 'step' ? 'Go to this step' : 'Show the work'}
          </button>
        ) : null}
        {activity.status === 'Degraded' && (
          <p className="muted">
            The live connection is down. This shows the last state that was saved.
          </p>
        )}
      </StepCard>
    </section>
  );
}
