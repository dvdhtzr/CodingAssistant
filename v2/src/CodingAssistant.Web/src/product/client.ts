import { ApiError, invalidateSession, sessionToken } from '../shared/api';
import type { ProductOperations } from './generated/product.generated';
import type { ProductOperations as NextOperations } from './generated/next.generated';
import { interviewView, decisionsView, decisionView, planReadView, planView } from './planningModel';
import { featureView, projectList, projectView, statusView, validId } from './model';

type Operations = ProductOperations & NextOperations;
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
  V9AgentRoster: { method: 'GET', route: '/api/agents/roster', status: 200 },
  V9LocalModels: { method: 'GET', route: '/api/models', status: 200 },
  V9RoleModels: { method: 'GET', route: '/api/projects/{projectId}/agent-models', status: 200 },
  V9InferenceLeases: { method: 'GET', route: '/api/projects/{projectId}/inference-leases', status: 200 },
  V9Interview: { method: 'GET', route: '/api/projects/{projectId}/interview', status: 200 },
  V9InterviewTurn: { method: 'POST', route: '/api/projects/{projectId}/interview/turns', status: 200 },
  V9DraftSpecification: { method: 'POST', route: '/api/projects/{projectId}/interview/specifications', status: 200 },
  V9ApproveSpecification: { method: 'POST', route: '/api/projects/{projectId}/interview/approval', status: 200 },
  V9Handoffs: { method: 'GET', route: '/api/projects/{projectId}/handoffs', status: 200 },
  V9RuntimeProfiles: { method: 'GET', route: '/api/runtime-profiles', status: 200 },
  V9ArchitectureReadiness: { method: 'GET', route: '/api/projects/{projectId}/architecture-readiness', status: 200 },
  V9ArchitectureDecisions: { method: 'GET', route: '/api/projects/{projectId}/architecture-decisions', status: 200 },
  V9ArchitectureHistory: { method: 'GET', route: '/api/projects/{projectId}/architecture-decisions/{topic}/history', status: 200 },
  V9RecommendArchitecture: { method: 'POST', route: '/api/projects/{projectId}/architecture-decisions/recommend', status: 201 },
  V9ProposeArchitecture: { method: 'POST', route: '/api/projects/{projectId}/architecture-decisions', status: 201 },
  V9ReviewArchitecture: { method: 'POST', route: '/api/projects/{projectId}/architecture-decisions/{topic}/review', status: 200 },
  V9ImplementationPlan: { method: 'GET', route: '/api/projects/{projectId}/implementation-plan', status: 200 },
  V9GeneratePlan: { method: 'POST', route: '/api/projects/{projectId}/implementation-plan/generate', status: 201 },
  V9ApprovePlan: { method: 'POST', route: '/api/projects/{projectId}/implementation-plan/approve', status: 200 },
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
      body?: Body<K>, topic?: string): Promise<Response<K>> {
    const operation = operations[id];
    if (operation.route.includes('{projectId}') && !validId(project)) throw new Error('Invalid project identifier');
    if (operation.route.includes('{topic}') && !/^[a-z][a-z0-9]*(?:-[a-z0-9]+)*$/.test(topic ?? '')) throw new Error('Invalid topic');
    let path = operation.route.replace('{projectId}', project ?? '').replace('{topic}', topic ?? '');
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
  roster(signal: AbortSignal) { return this.send('V9AgentRoster', signal); }
  roleModels(id: string, signal: AbortSignal) { return this.send('V9RoleModels', signal, id); }
  leases(id: string, signal: AbortSignal) { return this.send('V9InferenceLeases', signal, id, { limit: 200 }); }
  handoffs(id: string, signal: AbortSignal) { return this.send('V9Handoffs', signal, id); }
  async interview(id: string, signal: AbortSignal) { return interviewView(await this.send('V9Interview', signal, id), id); }
  async interviewTurn(id: string, body: Body<'V9InterviewTurn'>, signal: AbortSignal) {
    return interviewView(await this.send('V9InterviewTurn', signal, id, undefined, body), id);
  }
  async draftSpecification(id: string, body: Body<'V9DraftSpecification'>, signal: AbortSignal) {
    return interviewView(await this.send('V9DraftSpecification', signal, id, undefined, body), id);
  }
  async approveSpecification(id: string, body: Body<'V9ApproveSpecification'>, signal: AbortSignal) {
    return interviewView(await this.send('V9ApproveSpecification', signal, id, undefined, body), id);
  }
  async decisions(id: string, signal: AbortSignal) { return decisionsView(await this.send('V9ArchitectureDecisions', signal, id), id); }
  async decisionHistory(id: string, topic: string, signal: AbortSignal) {
    const result = decisionsView(await this.send('V9ArchitectureHistory', signal, id, undefined, undefined, topic), id);
    if (result.decisions.some(d => d.topic !== topic)) throw new Error('Wrong decision topic');
    return result;
  }
  async recommend(id: string, body: Body<'V9RecommendArchitecture'>, signal: AbortSignal) {
    return decisionView(await this.send('V9RecommendArchitecture', signal, id, undefined, body), id);
  }
  async propose(id: string, body: Body<'V9ProposeArchitecture'>, signal: AbortSignal) {
    return decisionView(await this.send('V9ProposeArchitecture', signal, id, undefined, body), id);
  }
  async reviewDecision(id: string, topic: string, body: Body<'V9ReviewArchitecture'>, signal: AbortSignal) {
    return decisionView(await this.send('V9ReviewArchitecture', signal, id, undefined, body, topic), id);
  }
  async plan(id: string, signal: AbortSignal) { return planReadView(await this.send('V9ImplementationPlan', signal, id), id); }
  async generatePlan(id: string, body: Body<'V9GeneratePlan'>, signal: AbortSignal) {
    return planView(await this.send('V9GeneratePlan', signal, id, undefined, body), id);
  }
  async approvePlan(id: string, body: Body<'V9ApprovePlan'>, signal: AbortSignal) {
    return planView(await this.send('V9ApprovePlan', signal, id, undefined, body), id);
  }
}

export function requestId(): string {
  return Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join('');
}
