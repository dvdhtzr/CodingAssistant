// The standalone workspace and the selected-project product reuse the same
// forms and preview/confirmation state. The embedded transport has a fixed
// generated operation allowlist and uses the authenticated product client.
export type WorkspaceTransport = {
  read<T>(path: string, signal: AbortSignal): Promise<T>;
  write<T>(project: string, path: string, body: object, signal: AbortSignal): Promise<T>;
};
export type WorkspaceBoundary = {
  transport?: WorkspaceTransport;
  claim?: () => (() => void) | null;
  claimOperation?: (
    operation: string,
    body: object,
  ) => {
    readback: (signal: AbortSignal) => Promise<unknown>;
    settle: (uncertain: boolean) => void;
  } | null;
  mutationBlocked?: boolean;
  onBusy?: (busy: boolean) => void;
  onChanged?: () => void;
};
