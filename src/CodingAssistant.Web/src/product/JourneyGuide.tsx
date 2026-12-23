import type { JourneyState } from './journeyModel';
import type { Destination } from './model';
import type { ActivityState } from './activity';
import { stageTitle, statusTitle, nextActionLabel, journeyAnchor } from './journeyPresentation';

export function JourneyGuide({
  state,
  destination,
  activity,
  reload,
  continueTo,
  onFloor,
  uncertain,
  reconciling,
  reconcile,
  error,
}: {
  state: JourneyState;
  destination: Destination;
  activity: ActivityState;
  reload: () => void;
  continueTo: (state: JourneyState) => void;
  onFloor: () => void;
  uncertain: boolean;
  reconciling: boolean;
  reconcile: () => void;
  error: string;
}) {
  const label = nextActionLabel(state);
  const away = state.destination !== destination;
  return (
    <section className="journey-guide" aria-label="Guided engineering journey">
      <div className="journey-heading">
        <h2>
          {state.status === 'owner-action'
            ? 'Your attention'
            : state.status === 'running' || state.status === 'queued'
              ? 'Team at work'
              : 'Project status'}
        </h2>
        <span className="journey-status" data-status={state.status}>
          {statusTitle[state.status]}
        </span>
      </div>
      <div className="journey-readback" role="status" aria-live="polite">
        <p className="journey-stage">
          {stageTitle[state.stage]} · {state.role}
        </p>
        <p>{state.reason}</p>
        {activity.status === 'Degraded' && (
          <p className="muted">
            The live connection is down. This shows the last state that was saved.
          </p>
        )}
      </div>
      {error && (
        <p role="alert" className="error">
          {error}
        </p>
      )}
      {uncertain || reconciling ? (
        <button className="primary" disabled={reconciling} onClick={reconcile}>
          Reconcile saved operation
        </button>
      ) : state.action === 'refresh' ? (
        <button className="journey-refresh" onClick={reload}>
          Refresh saved journey
        </button>
      ) : label ? (
        <div className="journey-next">
          <p>
            <strong>Next:</strong> {label}
          </p>
          {journeyAnchor(state) && (
            <button className="journey-jump" onClick={() => continueTo(state)}>
              {away ? 'Continue to ' + stageTitle[state.stage] : 'Go to recommended controls'}
            </button>
          )}
        </div>
      ) : away && journeyAnchor(state) ? (
        <button onClick={() => continueTo(state)}>Inspect current work</button>
      ) : null}
      {destination !== 'floor' && (
        <div className="journey-floor-anchor">
          <span>Engineering Floor keeps the team, saved work and current evidence together.</span>
          <button className="journey-jump" onClick={onFloor}>
            Open Engineering Floor
          </button>
        </div>
      )}
    </section>
  );
}
