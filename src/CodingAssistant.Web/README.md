# Frontend

React and TypeScript, built with Vite into `src/CodingAssistant.Host/wwwroot`. The host serves the result.

There are two bundles:

- **Product** (`product.html`, `src/product`) is the application at `http://127.0.0.1:5099/`.
- **Observatory** (`index.html`, `src/main.tsx`) is a read-only view of agent activity at `/observatory`. It is off unless `CodingAssistant__ObservatoryEnabled` is `true`.

## Build and test

```
npm ci
npm test
npm run build
npx playwright install chromium
npm run test:browser
```

You need Node.js 22 or later. The launchers at the repository root build the frontend when it is missing or out of date.

Use the application through the host. A Vite development server cannot sign in, because the host accepts sign-in only from its own address.

## Rules

- The owner token stays in memory. Never put it in storage, a cookie, a URL or a log.
- The browser requests work and shows saved records. The host decides what is allowed.
- Show missing evidence as missing. Do not infer that work passed, ran or is idle.

## Generated API types

The files in `src/product/generated` come from the host's own OpenAPI documents. Do not edit them.

To regenerate them after an API change, first write both documents to a new, empty folder outside the repository. Below, `OUT` stands for the full path of that folder:

1. Set the environment variable `CA_V9_SCHEMA_OUTPUT` to `OUT`.
2. From the repository root, run `dotnet test --project tests/CodingAssistant.Host.Tests --filter-class CodingAssistant.Host.Tests.V9ProductContractTests`.
3. Run the scripts below from this folder. They refuse to overwrite, so write to `OUT` and then copy the results over the files in `src/product/generated`.

```
node scripts/generate-product-contract.mjs OUT/core.openapi.json OUT/optional.openapi.json OUT/product.generated.ts OUT/report.json
node scripts/generate-next-contract.mjs OUT/core.openapi.json OUT/optional.openapi.json OUT/next.generated.ts
node scripts/generate-engineering-contract.mjs OUT/core.openapi.json OUT/optional.openapi.json OUT/engineering.generated.ts
node scripts/generate-coordination-contract.mjs OUT/core.openapi.json OUT/optional.openapi.json OUT/coordination.generated.ts
node scripts/generate-advanced-contract.mjs OUT/core.openapi.json OUT/optional.openapi.json OUT/advanced.generated.ts OUT/capabilities.generated.ts
```

**Known problem:** the first script fails today because the host does not describe the response of `workflow-reset`. The other scripts work.

The earlier versions of this page and of the contract notes are in [`archive/src/CodingAssistant.Web`](../../archive/src/CodingAssistant.Web).
