/**
 * What this page may ask the host for, and the owner's phrase that approves a passage. It is kept
 * apart from the request code so that every rule here is read by a test, not only by the browser.
 */
const idPattern = /^[a-f0-9]{32}$/;

/** The only addresses this page sends. Anything else is a bug here, not a refusal from the host. */
export type Call =
  | { kind: 'read' }
  | { kind: 'preview'; id: string }
  | { kind: 'approve'; id: string }
  | { kind: 'discard'; id: string };

export function route(call: Call): { path: string; method: string } {
  if (call.kind === 'read') return { path: '/read', method: 'POST' };
  if (!idPattern.test(call.id)) throw new Error('Invalid staged passage');
  if (call.kind === 'discard') return { path: '/staged/' + call.id, method: 'DELETE' };
  return { path: '/staged/' + call.id + '/' + call.kind, method: 'POST' };
}

/** The owner's own phrase, checked here too so a mistyped one never leaves the page. */
export function requireApproval(confirmation: string): string {
  if (!/^APPROVE KNOWLEDGE [a-f0-9]{64}$/.test(confirmation ?? ''))
    throw new Error('Invalid confirmation preview');
  return confirmation;
}

/** One address per line, as the owner pastes them. Blank lines are not addresses. */
export const addressesOf = (value: string): string[] =>
  value
    .split('\n')
    .map((line) => line.trim())
    .filter((line) => line.length > 0);
