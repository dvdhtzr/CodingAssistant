import { useEffect, useRef, useState } from 'react';
import { ProductError } from './client';
import { useProjectScope } from './scope';
import type { OutcomeReader } from './mutationLedger';

// No mutation is replayed. Even a successful response is followed by fresh persisted readback.
// A lost response, failed readback or unmount fences this project until explicit reconciliation
// of the original readback. The fence is browser-session coordination, not new Host authority.
export function useOwnerAction(onBusy: (busy: boolean) => void, reload: () => void) {
  const { client, projectId, invalidate, ledger, mutationState } = useProjectScope();
  const active = useRef<AbortController | null>(null);
  const releaseClaim = useRef<((uncertain: boolean) => void) | null>(null);
  const mounted = useRef(true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const uncertain = mutationState === 'uncertain';
  useEffect(() => {
    mounted.current = true;
    return () => {
      mounted.current = false;
      active.current?.abort();
      releaseClaim.current?.(true);
      releaseClaim.current = null;
      if (active.current) onBusy(false);
    };
  }, [onBusy]);
  function begin(settle: (uncertain: boolean) => void) {
    const abort = new AbortController();
    active.current = abort;
    releaseClaim.current = settle;
    setBusy(true);
    onBusy(true);
    setError('');
    return abort;
  }
  function finish(abort: AbortController, unconfirmed: boolean) {
    if (active.current !== abort) return;
    active.current = null;
    releaseClaim.current?.(unconfirmed || abort.signal.aborted);
    releaseClaim.current = null;
    if (mounted.current) {
      setBusy(false);
      onBusy(false);
    }
  }
  async function run<T>(
    action: (signal: AbortSignal) => Promise<unknown>,
    readback: (signal: AbortSignal) => Promise<T>,
    confirmed?: (saved: T) => boolean,
  ) {
    if (active.current) return false;
    const claim = ledger.begin(projectId, readback);
    if (!claim) return false;
    const abort = begin(claim.settle);
    let succeeded = false,
      unconfirmed = false;
    try {
      await action(abort.signal);
      succeeded = true;
    } catch (failure) {
      // Server validation refusal is distinct from loss of the response or
      // timeout; the latter always requires a further explicit reconciliation.
      unconfirmed =
        !(failure instanceof ProductError) ||
        failure.status >= 500 ||
        [408, 499].includes(failure.status);
      if (mounted.current && !abort.signal.aborted)
        setError(
          failure instanceof ProductError
            ? (failure.code ?? 'Request failed (' + failure.status + ')')
            : 'Request outcome not confirmed. No automatic retry.',
        );
    }
    try {
      if (!abort.signal.aborted) {
        const saved = await readback(abort.signal);
        if (succeeded && confirmed && !confirmed(saved))
          throw Error('Exact saved approval was not confirmed');
      }
      if (mounted.current && !abort.signal.aborted) {
        invalidate();
        reload();
      }
    } catch {
      unconfirmed = true;
      if (mounted.current && !abort.signal.aborted)
        setError('Saved outcome could not be read. Refresh before another action.');
    } finally {
      finish(abort, unconfirmed);
    }
    return succeeded && !unconfirmed && !abort.signal.aborted;
  }
  async function reconcile(readback: OutcomeReader) {
    if (active.current) return;
    const claim = ledger.reconcile(projectId, readback);
    if (!claim || !claim.reader) return;
    const abort = begin(claim.settle);
    let unconfirmed = true;
    try {
      await claim.reader(abort.signal);
      if (!abort.signal.aborted) {
        unconfirmed = false;
        if (mounted.current) {
          setError('');
          invalidate();
          reload();
        }
      }
    } catch {
      if (mounted.current && !abort.signal.aborted)
        setError('Unable to read the exact saved operation. No new action authorized.');
    } finally {
      finish(abort, unconfirmed);
    }
  }
  return {
    client,
    projectId,
    busy: busy || mutationState === 'busy',
    localBusy: busy,
    error,
    uncertain,
    run,
    reconcile,
  };
}
