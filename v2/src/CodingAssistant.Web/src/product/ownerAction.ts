import { useEffect, useRef, useState } from 'react';
import { ProductError } from './client';
import { useProjectScope } from './scope';

// No mutation is replayed. Even a successful response is followed by fresh persisted readback.
// Uncertain results block further actions until an explicit successful refresh.
export function useOwnerAction(onBusy: (busy: boolean) => void, reload: () => void) {
  const { client, projectId, invalidate, claimMutation } = useProjectScope();
  const active = useRef<AbortController | null>(null);
  const releaseClaim = useRef<(() => void) | null>(null);
  const mounted = useRef(true);
  const [busy,setBusy]=useState(false);
  const [error,setError]=useState('');
  const [uncertain,setUncertain]=useState(false);
  useEffect(()=>{
    mounted.current=true;
    return ()=>{mounted.current=false; active.current?.abort(); releaseClaim.current?.(); releaseClaim.current=null; if(active.current) onBusy(false);};
  },[onBusy]);
  async function run(action:(signal:AbortSignal)=>Promise<unknown>, readback:(signal:AbortSignal)=>Promise<unknown>) {
    if(active.current||uncertain)return false;
    const release=claimMutation();if(!release)return false;
    releaseClaim.current=release;
    const abort=new AbortController();
    active.current=abort;
    setBusy(true);onBusy(true);setError('');
    let succeeded=false;
    try {
      await action(abort.signal);
      succeeded=true;
    }catch(failure){
      if(mounted.current&&!abort.signal.aborted)
        setError(failure instanceof ProductError?(failure.code??'Request failed ('+failure.status+')'):'Request outcome not confirmed. No automatic retry.');
    }
    try{
      if(!abort.signal.aborted)await readback(abort.signal);
      if(mounted.current&&!abort.signal.aborted){setUncertain(false);invalidate();reload();}
    }catch{
      if(mounted.current&&!abort.signal.aborted){
        setUncertain(true);setError('Saved outcome could not be read. Refresh before another action.');
      }
    }finally{
      if(active.current===abort){active.current=null;if(releaseClaim.current===release){release();releaseClaim.current=null;}}
      if(mounted.current){setBusy(false);onBusy(false);}
    }
    return succeeded&&!abort.signal.aborted;
  }
  async function reconcile(readback:(signal:AbortSignal)=>Promise<unknown>){
    if(active.current)return;
    const release=claimMutation();if(!release)return;releaseClaim.current=release;
    const abort=new AbortController();active.current=abort;setBusy(true);onBusy(true);
    try{await readback(abort.signal);if(mounted.current&&!abort.signal.aborted){setUncertain(false);setError('');invalidate();reload();}}
    catch{if(mounted.current&&!abort.signal.aborted){setUncertain(true);setError('Unable to read saved state. No new action authorized.');}}
    finally{if(active.current===abort){active.current=null;if(releaseClaim.current===release){release();releaseClaim.current=null;}}if(mounted.current){setBusy(false);onBusy(false);}}
  }
  return {client,projectId,busy,error,uncertain,run,reconcile};
}
