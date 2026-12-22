# Frontend

React and TypeScript, built with Vite into `src/CodingAssistant.Host/wwwroot`. The host serves the result.

There are two bundles:

- **Product** (`product.html`, `src/product`) is the application at `http://127.0.0.1:5099/`.
- **Observatory** (`index.html`, `src/main.tsx`) is a read-only view of agent activity at `/observatory`. It is off unless `CodingAssistant__ObservatoryEnabled` is `true`.

## Build and test

```
npm ci
npm run lint
npm run format:check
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

```
npm run api-types              regenerate them after an API change
npm run api-types -- --check   change nothing; fail when they are out of date
```

Both need the .NET SDK. They start the host in a test, read its documents and run the generators in `scripts`. When a generator stops with an error, the host does not describe an operation the way the frontend expects: fix the endpoint, or the field list in that generator.

The earlier versions of this page and of the contract notes are in [`archive/src/CodingAssistant.Web`](../../archive/src/CodingAssistant.Web).
