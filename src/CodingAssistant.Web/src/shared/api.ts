// Reusable same-origin read client and Windows browser-session bootstrap.
// The Observatory has a separate fixed-path, qualification-only consent mutation client.
// No owner token, localStorage, cookies, query-string credentials or arbitrary external URL.
export class ApiError extends Error {
  constructor(
    readonly status: number,
    readonly errorCode: string | null = null,
  ) {
    super('Request failed (' + status + ')');
  }
}

async function responseError(response: Response): Promise<ApiError> {
  let code: string | null = null;
  try {
    const body: unknown = await response.json();
    if (
      body !== null &&
      typeof body === 'object' &&
      'error' in body &&
      typeof body.error === 'string' &&
      /^[A-Z0-9_]{3,80}$/.test(body.error)
    )
      code = body.error;
  } catch {
    // The status remains useful when the host returned no readable error envelope.
  }
  return new ApiError(response.status, code);
}

let session: { token: string; expires: number } | undefined;
let pending: Promise<string> | undefined;

export function sessionToken(): Promise<string> {
  if (session && session.expires > Date.now() + 60_000) return Promise.resolve(session.token);
  if (!pending) {
    pending = fetch('/api/local-session', {
      method: 'POST',
      headers: { 'X-CodingAssistant-Client': 'mission-control' },
      cache: 'no-store',
      credentials: 'omit',
    })
      .then(async (response) => {
        if (!response.ok) throw new ApiError(response.status);
        const value: { sessionToken: string; lifetimeSeconds: number } = await response.json();
        if (
          !/^[a-f0-9]{64}$/.test(value.sessionToken) ||
          !Number.isFinite(value.lifetimeSeconds) ||
          value.lifetimeSeconds <= 0
        )
          throw new Error('Invalid session response');
        session = { token: value.sessionToken, expires: Date.now() + value.lifetimeSeconds * 1000 };
        return session.token;
      })
      .finally(() => {
        pending = undefined;
      });
  }
  return pending;
}

export function invalidateSession(token: string): void {
  if (session?.token === token) session = undefined;
}

export async function getJson<T>(path: string, signal: AbortSignal): Promise<T> {
  if (!path.startsWith('/api/') || path.startsWith('//')) throw new Error('Invalid API path');
  for (let attempt = 0; attempt < 2; attempt++) {
    const token = await sessionToken();
    const response = await fetch(path, {
      headers: { Authorization: 'Bearer ' + token },
      credentials: 'omit',
      cache: 'no-store',
      signal,
    });
    if (response.status === 401 && attempt === 0) {
      if (session?.token === token) session = undefined;
      continue;
    }
    if (!response.ok) throw await responseError(response);
    return (await response.json()) as T;
  }
  throw new ApiError(401);
}

export function projectPath(id: string): string {
  if (!/^[a-f0-9]{32}$/.test(id)) throw new Error('Invalid project identifier');
  return '/api/projects/' + id;
}
