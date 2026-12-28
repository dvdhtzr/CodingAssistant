// Generated from authenticated isolated Host OpenAPI. Do not edit.
// Schema types are not authorization or runtime validators. Open JSON remains unknown.
export interface ProductSchemas {
  readonly "ActivityEventView": { readonly "actor": string; readonly "category": string; readonly "createdUtc": string; readonly "kind": string; readonly "label": string; readonly "model": (null) | (string); readonly "origin": string; readonly "payload": ProductSchemas["JsonElement"]; readonly "referenceId": (null) | (string); readonly "referenceSequence": (null) | (number) | (string); readonly "referenceType": (null) | (string); readonly "sequence": (number) | (string); readonly "sourceSha256": (null) | (string); readonly "toActor": (null) | (string); };
  readonly "ActivityPage": { readonly "events": ReadonlyArray<ProductSchemas["ActivityEventView"]>; readonly "nextAfter": (number) | (string); };
  readonly "CreateProjectRequest": { readonly "objective": (null) | (string); readonly "requestId": (null) | (string); readonly "title": (null) | (string); };
  readonly "DocumentationFramework": number;
  readonly "DocumentationLanguage": number;
  readonly "DocumentationStability": number;
  readonly "FeatureAvailabilityView": { readonly "documentationFetchEnabled": boolean; readonly "knowledgeEnabled": boolean; readonly "mcpFixtureEnabled": boolean; readonly "observatoryEnabled": boolean; readonly "observatoryProtectedCaptureEnabled": boolean; readonly "observatoryRoleCoverageEnabled": boolean; };
  readonly "JsonElement": unknown;
  readonly "LocalSessionView": { readonly "lifetimeSeconds": (number) | (string); readonly "sessionToken": string; };
  readonly "ProjectFrameworkTarget": { readonly "framework": ProductSchemas["DocumentationFramework"]; readonly "frameworkVersion": string; readonly "requiredLanguage"?: ProductSchemas["DocumentationLanguage"]; };
  readonly "ProjectLanguageTarget": { readonly "language": ProductSchemas["DocumentationLanguage"]; readonly "languageVersion": string; readonly "runtimeFamily": string; readonly "stability": ProductSchemas["DocumentationStability"]; };
  readonly "ProjectView": { readonly "createdUtc": string; readonly "frameworkTarget": (null) | (ProductSchemas["ProjectFrameworkTarget"]); readonly "frameworkTargetDigest": (null) | (string); readonly "id": string; readonly "languageTarget": (null) | (ProductSchemas["ProjectLanguageTarget"]); readonly "languageTargetDigest": (null) | (string); readonly "objective": string; readonly "revision": (number) | (string); readonly "title": string; };
  readonly "ResetWorkflowRequest": { readonly "confirmation": (null) | (string); readonly "requestId": (null) | (string); readonly "scope": (null) | (string); };
  readonly "ResetWorkflowResult": { readonly "reset": boolean; readonly "scope": (null) | (string); };
  readonly "StatusView": { readonly "executionEnabled": boolean; readonly "generation": string; readonly "localOnly": boolean; readonly "product": string; };
}

export interface ProductOperations {
  readonly "V9Status": { readonly method: "GET"; readonly route: "/api/status"; readonly path: never; readonly query: never; readonly body: never; readonly response: ProductSchemas["StatusView"]; readonly status: 200; };
  readonly "V9Features": { readonly method: "GET"; readonly route: "/api/features"; readonly path: never; readonly query: never; readonly body: never; readonly response: ProductSchemas["FeatureAvailabilityView"]; readonly status: 200; };
  readonly "V9LocalSession": { readonly method: "POST"; readonly route: "/api/local-session"; readonly path: never; readonly query: never; readonly body: never; readonly response: ProductSchemas["LocalSessionView"]; readonly status: 200; };
  readonly "V9ListProjects": { readonly method: "GET"; readonly route: "/api/projects"; readonly path: never; readonly query: { readonly "limit"?: (number) | (string); }; readonly body: never; readonly response: ReadonlyArray<ProductSchemas["ProjectView"]>; readonly status: 200; };
  readonly "V9CreateProject": { readonly method: "POST"; readonly route: "/api/projects"; readonly path: never; readonly query: never; readonly body: ProductSchemas["CreateProjectRequest"]; readonly response: ProductSchemas["ProjectView"]; readonly status: 201; };
  readonly "V9GetProject": { readonly method: "GET"; readonly route: "/api/projects/{projectId}"; readonly path: { readonly "projectId": string; }; readonly query: never; readonly body: never; readonly response: ProductSchemas["ProjectView"]; readonly status: 200; };
  readonly "V9DeleteProject": { readonly method: "DELETE"; readonly route: "/api/projects/{projectId}"; readonly path: { readonly "projectId": string; }; readonly query: never; readonly body: never; readonly response: void; readonly status: 204; };
  readonly "V9ResetWorkflow": { readonly method: "POST"; readonly route: "/api/projects/{projectId}/workflow-reset"; readonly path: { readonly "projectId": string; }; readonly query: never; readonly body: ProductSchemas["ResetWorkflowRequest"]; readonly response: ProductSchemas["ResetWorkflowResult"]; readonly status: 200; };
  readonly "V9ProjectActivity": { readonly method: "GET"; readonly route: "/api/projects/{projectId}/activity"; readonly path: { readonly "projectId": string; }; readonly query: { readonly "after"?: (number) | (string); readonly "category"?: string; readonly "limit"?: (number) | (string); }; readonly body: never; readonly response: ProductSchemas["ActivityPage"]; readonly status: 200; };
}
