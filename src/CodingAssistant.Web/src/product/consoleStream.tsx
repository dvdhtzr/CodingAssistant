import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import { useProjectScope } from './scope';
import { streamMatches, type StreamFilter } from './diagnosticsModel';
import type { ActivityState } from './activity';
import type { Activity } from './model';

/** What the session log shows and what the inspector reports about it.
 *
 * The log sits at the foot of the shell and the inspector sits at its right, but the two
 * must never disagree about which events are on screen, whether the display is held, or
 * what the connection is doing. So the state lives here, once, and both regions read it. */
export type ConsoleStream = {
  /** The activity the log is drawing: live, held by pause, or a frozen snapshot. */
  displayed: ActivityState;
  /** The events on screen, after the project scope and the category filter. */
  rows: readonly Activity[];
  /** The live activity, whatever the display is holding. */
  live: ActivityState;
  filter: StreamFilter;
  setFilter: (filter: StreamFilter) => void;
  paused: boolean;
  setPaused: (paused: boolean) => void;
  frozen: boolean;
  toggleFrozen: () => void;
  /** Events the Host recorded while the display was held. */
  behind: number;
  /** LIVE, DEGRADED, STALE, PAUSED or FROZEN: never a guess. */
  connection: string;
};

const StreamContext = createContext<ConsoleStream | null>(null);

export function StreamScope({
  activity,
  children,
}: {
  activity: ActivityState;
  children: ReactNode;
}) {
  const { projectId } = useProjectScope();
  const [filter, setFilter] = useState<StreamFilter>('All');
  const [paused, setPaused] = useState(false);
  const [frozen, setFrozen] = useState<ActivityState | null>(null);
  const [held, setHeld] = useState<ActivityState | null>(null);

  // Pause holds the display at the events already shown; the Host keeps working and the
  // readback keeps running, so resuming reveals everything that arrived meanwhile.
  useEffect(() => {
    if (paused) setHeld((old) => old ?? activity);
    else setHeld(null);
  }, [paused, activity]);

  const displayed = frozen ?? (paused ? (held ?? activity) : activity);
  const scoped = displayed.projectId === projectId;
  const rows = useMemo(
    () => (scoped ? displayed.feed.events.filter((e) => streamMatches(e, filter)) : []),
    [scoped, displayed, filter],
  );
  const toggleFrozen = useCallback(() => setFrozen((old) => (old ? null : displayed)), [displayed]);

  const value = useMemo<ConsoleStream>(
    () => ({
      displayed,
      rows,
      live: activity,
      filter,
      setFilter,
      paused,
      setPaused,
      frozen: !!frozen,
      toggleFrozen,
      behind: paused && held ? Math.max(0, activity.feed.cursor - held.feed.cursor) : 0,
      connection: frozen
        ? 'FROZEN'
        : paused
          ? 'PAUSED'
          : activity.status === 'Live'
            ? 'LIVE'
            : activity.status === 'Degraded'
              ? 'DEGRADED'
              : activity.status === 'Stale'
                ? 'STALE'
                : activity.status.toUpperCase(),
    }),
    [displayed, rows, activity, filter, paused, frozen, held, toggleFrozen],
  );
  return <StreamContext.Provider value={value}>{children}</StreamContext.Provider>;
}

/** Throws nothing and reads nothing when the shell has no stream: a region rendered
 * outside the scope simply reports an unavailable display rather than inventing one. */
export function useConsoleStream(): ConsoleStream | null {
  return useContext(StreamContext);
}
