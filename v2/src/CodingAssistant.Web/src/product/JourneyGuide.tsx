import type {JourneyState} from './journeyModel';
import type {Destination} from './model';
import type {ActivityState} from './activity';
import {stageTitle,statusTitle,nextActionLabel,journeyAnchor} from './journeyPresentation';

export function JourneyGuide({state,destination,activity,reload,continueTo,uncertain,reconciling,reconcile,error}:{
  state:JourneyState;destination:Destination;activity:ActivityState;reload:()=>void;
  continueTo:(state:JourneyState)=>void;uncertain:boolean;reconciling:boolean;reconcile:()=>void;error:string
}){
  const label=nextActionLabel(state);
  const away=state.destination!==destination;
  return <section className="journey-guide" aria-label="Guided engineering journey">
    <div className="journey-heading"><h2>{state.status==='owner-action'?'Your attention':state.status==='running'||state.status==='queued'?'Team at work':'Project status'}</h2><span className="journey-status" data-status={state.status}>{statusTitle[state.status]}</span></div>
    <div className="journey-readback" role="status" aria-live="polite">
      <p className="journey-stage">{stageTitle[state.stage]} · {state.role}</p>
      <p>{state.reason}</p>
      {activity.status==='Degraded'&&<p className="muted">Activity connection unavailable; using saved Host readback.</p>}
    </div>
    {error&&<p role="alert" className="error">{error}</p>}
    {uncertain||reconciling?<button className="primary" disabled={reconciling} onClick={reconcile}>Reconcile saved operation</button>:
      state.action==='refresh'?<button onClick={reload}>Refresh saved journey</button>:
      label&&(away||!['conversation','planning'].includes(destination))?<div className="journey-next"><p><strong>Next:</strong> {label}</p>
        {journeyAnchor(state)&&<button className={away&&(state.status==='owner-action'||state.status==='ready')&&!state.action?.startsWith('inspect-')?'primary':'journey-jump'} onClick={()=>continueTo(state)}>{away?'Continue to '+stageTitle[state.stage]:'Go to recommended controls'}</button>}</div>:
      away&&journeyAnchor(state)?<button onClick={()=>continueTo(state)}>Inspect current work</button>:null}
  </section>;
}
