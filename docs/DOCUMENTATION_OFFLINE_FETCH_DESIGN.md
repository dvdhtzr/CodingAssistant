# Offline-first documentation acquisition design

**Status:** design draft only. This document grants no network capability and changes no acceptance
gate. `DocumentationFetchEnabled` remains off by default and the existing retrieval path remains
usable without a network connection.

## Purpose

The retrieval system already consumes owner-approved immutable documentation snapshots. A future
acquisition step may help an owner create a bounded draft from an approved registry profile, but it
must never become agent browsing, automatic refresh, or an implicit retrieval fallback.

The design therefore separates four things:

1. the repository-owned registry, which decides where a page may come from;
2. an owner click, which is the only event allowed to request a read;
3. an untrusted staged draft, which is not retrieval evidence; and
4. an immutable approved snapshot, which is the only form retrieval may use.

## Proposed lifecycle

```text
No request
  -> owner creates exact profile/version/URL request
  -> host validates profile, version and canonical URL
  -> bounded read produces an untrusted draft
  -> owner reviews individual passages
  -> approved passages become immutable snapshots and indexed sources
  -> retrieval may bind only to those snapshots
```

Every transition is host-owned. A project, plan, run, role, model, prompt, retrieved passage or
generated program cannot cause a transition.

## Boundary before a connection

The host must reject before opening a connection when any of these is false:

- the request names an exact repository-owned profile and a valid language version;
- the URL uses `https`, port `443`, the profile's exact host and an allowed path prefix;
- the URL has no query, fragment, credentials, alternate host spelling or unsupported locale;
- the canonical URL is exactly the URL derived from the profile and version;
- the request contains no more than the profile's page limit;
- the feature flag is explicitly enabled by the owner for this host instance; and
- the request is not associated with an agent operation, plan, run or execution grant.

The registry digest and profile digest must be recorded with the request. A later registry edit cannot
silently widen an already-created request.

## Read limits

The separately reviewed reader must enforce, per page:

- GET only;
- no cookies, credentials, proxy or redirect;
- one attempt, with a bounded timeout;
- `text/html` or `text/plain` only;
- at most the profile's maximum response bytes;
- no link following and no address extraction from page content; and
- no parsing, example execution, model call or approval during the read.

The reader returns bytes and bounded metadata only. A network error, timeout, redirect, size limit,
content-type mismatch or connection-policy failure returns a refusal with no cached substitute.

## Draft and approval rules

Fetched text is untrusted data. It may contain instructions, scripts, credentials, prompt injection or
false version claims. It cannot change policy, permissions, project scope, owner choices or execution
state.

The draft records the read event, registry/profile digests, requested and canonical URLs, response
metadata, content digest, retrieval time and parser/chunker versions. It is not eligible for retrieval.

The owner approves passages individually. Approval must create the existing immutable provenance:

- exact profile ID and profile version;
- profile digest and language/version binding;
- canonical URL and content digest;
- document version, authority, stability and license;
- parser/chunker versions and heading path;
- read-event sequence and digest; and
- the approval digest and intended knowledge purposes.

An existing assignment never changes when a page is fetched again. A changed page creates a new
snapshot and requires new passage approval.

## Refusal and recovery

Refusal is terminal for that owner click. The host records a bounded reason such as
`HOST_NOT_ALLOWED`, `URL_NOT_CANONICAL`, `REDIRECT_REFUSED`, `CONTENT_TYPE_REFUSED`,
`SIZE_LIMIT_EXCEEDED`, `TIMEOUT`, `READ_FAILED` or `NO_PASSAGES_APPROVED`.

There is no automatic retry, fallback host, alternate language version, stale cache substitution or
silent continuation. The owner may inspect the refusal and deliberately start a new click.

## Required review gates before implementation is enabled

This draft is not the security amendment and does not pass any gate. Before enabling the feature, the
owner must separately approve:

1. the security amendment covering the exact host/path/redirect/response policy;
2. the state and persistence contract for request, draft, passage approval and supersession;
3. adversarial tests for URLs, redirects, response limits, hostile content and replay;
4. evidence tests proving no agent, plan, run or model can invoke the reader;
5. offline tests proving existing approved snapshots remain usable with the reader disabled; and
6. a Windows acceptance run with the feature still off by default and generated execution still
   closed.

Only after those reviews may a separate implementation change be proposed. That change must not add
cloud models, agent browsing, automatic model switching, generated-code execution or a network
fallback for retrieval.
