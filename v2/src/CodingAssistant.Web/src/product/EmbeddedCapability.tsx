import {useMemo} from 'react';
import {useProjectScope} from './scope';
import {scopedCapabilityTransport} from './capabilityTransport';
import {ProjectKnowledge} from '../knowledge/Knowledge';
import {ProjectCapabilities} from '../capabilities/Capabilities';
import type {RoleOperation} from '../knowledge/knowledgeApi';
export function EmbeddedCapability({kind,role,onBusy,onMcp}:{kind:'knowledge'|'mcp';role?:RoleOperation;onBusy:(busy:boolean)=>void;onMcp?:()=>void}){
  const {client,projectId,claimMutation,invalidate}=useProjectScope();
  const transport=useMemo(()=>scopedCapabilityTransport(client,projectId,kind),[client,projectId,kind]);
  const boundary={project:projectId,transport,claim:claimMutation,onBusy,onChanged:invalidate};
  return <section><h2>{kind==='knowledge'?'Agent Knowledge':'Agent capabilities — MCP fixture'}</h2>
    {kind==='knowledge'?<ProjectKnowledge {...boundary} initialRole={role} onMcp={onMcp}/>:<ProjectCapabilities {...boundary}/>}
  </section>;
}
