import { ApiError, invalidateSession, sessionToken } from '../shared/api';
import type { ProductOperations } from './generated/product.generated';
import { featureView, projectList, projectView, statusView, validId } from './model';

type Operations = ProductOperations;
type Response<K extends keyof Operations> = Operations[K]['response'];
type Body<K extends keyof Operations> = Operations[K]['body'];
type CoreId = Exclude<keyof Operations, 'V9LocalSession'>;
const operations = {
  V9Status: { method: 'GET', route: '/api/status', status: 200 },
  V9Features: { method: 'GET', route: '/api/features', status: 200 },
  V9ListProjects: { method: 'GET', route: '/api/projects', status: 200 },
  V9CreateProject: { method: 'POST', route: '/api/projects', status: 201 },
  V9GetProject: { method: 'GET', route: '/api/projects/{projectId}', status: 200 },
  V9DeleteProject: { method: 'DELETE', route: '/api/projects/{projectId}', status: 204 },
  V9ProjectActivity: { method: 'GET', route: '/api/projects/{projectId}/activity', status: 200 },
} as const satisfies { [K in CoreId]: Pick<Operations[K], 'method' | 'route' | 'status'> };

export class ProductError extends ApiError {
  constructor(status: number, readonly code: string | null) { super(status); }
}

export class ProductClient {
  // Explicit owner-token entry is in memory only, for Hosts without Windows bootstrap.
  constructor(private readonly manualToken: string | null = null) {
    if (manualToken !== null && !/^[a-f0-9]{64}$/.test(manualToken)) throw new Error('Invalid owner token format');
  }

  token = (): Promise<string> => this.manualToken !== null ? Promise.resolve(this.manualToken) : sessionToken();

  private async send<K extends CoreId>(id: K, signal: AbortSignal, project?: string, query?: Operations[K]['query'],
      body?: Body<K>): Promise<Response<K>> {
    const operation = operations[id];
    if (operation.route.includes('{projectId}') && !validId(project)) throw new Error('Invalid project identifier');
    let path = operation.route.replace('{projectId}', project ?? '');
    if (query) path += '?' + new URLSearchParams(Object.entries(query).map(([key, value]) => [key, String(value)])).toString();
    const read = operation.method === 'GET';
    for (let attempt = 0; attempt < (read && this.manualToken === null ? 2 : 1); attempt++) {
      const token = await this.token();
      if (signal.aborted) throw new DOMException('Aborted', 'AbortError');
      const response = await fetch(path, {
        method: operation.method, signal, cache: 'no-store', credentials: 'omit', redirect: 'error',
        headers: { Authorization: 'Bearer ' + token, ...(body === undefined ? {} : { 'Content-Type': 'application/json' }) },
        ...(body === undefined ? {} : { body: JSON.stringify(body) }),
      });
      if (response.status === 401 && this.manualToken === null) {
        invalidateSession(token);
        if (read && attempt === 0) continue;
      }
      if (response.status !== operation.status) {
        let code: string | null = null;
        try {
          const value: unknown = await response.json();
          if (value && typeof value === 'object' && 'error' in value && typeof value.error === 'string' &&
              /^[A-Z0-9_]{1,80}$/.test(value.error)) code = value.error;
        } catch { /* Empty auth errors are expected. */ }
        throw new ProductError(response.status, code);
      }
      return (operation.status === 204 ? undefined : await response.json()) as Response<K>;
    }
    throw new ProductError(401, null);
  }

  async status(signal: AbortSignal) { return statusView(await this.send('V9Status', signal)); }
  async features(signal: AbortSignal) { return featureView(await this.send('V9Features', signal)); }
  async projects(signal: AbortSignal) { return projectList(await this.send('V9ListProjects', signal, undefined, { limit: 100 })); }
  async project(id: string, signal: AbortSignal) { return projectView(await this.send('V9GetProject', signal, id), id); }
  async create(body: Body<'V9CreateProject'>, signal: AbortSignal) {
    return projectView(await this.send('V9CreateProject', signal, undefined, undefined, body));
  }
  delete(id: string, signal: AbortSignal) { return this.send('V9DeleteProject', signal, id); }
  activity(id: string, after: number, signal: AbortSignal) {
    return this.send('V9ProjectActivity', signal, id, { after, limit: 200 });
  }
}

export function requestId(): string {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('');
}
