// Read-only model identity from the host. Model assignment is fixed policy.
export interface AgentRoleSelection {
  role:string; model:string; overridden:boolean; source:string;
}
