import {currentDecision,requiredTopics,type Decision,type Specification,type Plan} from './planningModel.ts';
import type {JourneyState} from './journeyModel.ts';
import type {Destination} from './model.ts';

// Presentation only. No new approval eligibility or inferred persisted state.
export function planningFocus(spec:Specification|null,decisions:readonly Decision[],plan:Plan|null,journey:JourneyState):string{
  if(!spec||spec.status!=='Approved')return 'specification';
  if(journey.stage==='architecture'&&journey.topic&&requiredTopics.some(t=>t===journey.topic))return journey.topic;
  const unresolved=requiredTopics.find(topic=>!decisions.some(d=>d.topic===topic&&d.status==='Approved'&&currentDecision(d,spec)));
  if(unresolved)return unresolved;
  return 'plan';
}
export function decisionState(decision:Decision|undefined,spec:Specification|null):string{
  if(!decision)return 'Not requested';
  if(!currentDecision(decision,spec))return 'Historical / stale';
  return decision.effectiveStatus;
}
export function collaborationLanding(journey:JourneyState):Destination{
  return journey.destination==='planning'?'planning':'conversation';
}
export function conversationFocus(spec:Specification|null,ready:boolean,answers:number,journey:JourneyState):'question'|'draft'|'specification'{
  if(journey.action==='answer-question'||journey.action==='begin-discovery')return 'question';
  if(spec?.status==='Draft'||spec?.status==='Approved')return 'specification';
  return ready&&answers>0?'draft':'question';
}
