// The standalone workspace and the selected-project product reuse the same
// forms and preview/confirmation state. The embedded transport has a fixed
// generated operation allowlist and uses the authenticated product client.
export type WorkspaceTransport = {
  read<T>(path:string,signal:AbortSignal):Promise<T>;
  write<T>(project:string,path:string,body:object,signal:AbortSignal):Promise<T>;
};
export type WorkspaceBoundary = {
  transport?:WorkspaceTransport;
  claim?:()=>((()=>void)|null);
  onBusy?:(busy:boolean)=>void;
  onChanged?:()=>void;
};
