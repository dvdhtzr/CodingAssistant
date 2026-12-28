# Documentation fetch security amendment — draft for owner review

**Status:** proposed wording only. This is not an active amendment. It does not enable
`DocumentationFetchEnabled`, network access, agent browsing or automatic retrieval.

## Proposed security decision

The owner may perform a bounded, read-only documentation acquisition act against a repository-owned
documentation profile. The act creates untrusted staged data only. Retrieval, inference and project
work may use documentation only after the owner approves exact passages and the host creates an
immutable snapshot with complete provenance.

This permission is limited to documentation acquisition. It does not authorize generated-code
execution, source writes, project changes, tool use, model selection, cloud inference or production
behavior.

## Mandatory controls

The amendment would require all of the following:

1. The feature remains disabled by default and configuration alone cannot pass validation until this
   amendment and the qualification evidence are accepted.
2. Only an authenticated owner action may create a fetch request. No agent, prompt, plan, run, role,
   model or generated artifact may create one or supply its address.
3. The request binds an exact registry digest, profile ID/version, language version and canonical URL
   set before a connection is attempted.
4. Only HTTPS port 443, the exact registry host, and the exact profile path prefixes are allowed.
   Queries, fragments, credentials, alternate locales and alternate hosts are refused.
5. The reader sends GET only, with no cookies, credentials, proxy, redirect following or link
   following. It accepts only the profile content type and bounded UTF-8/US-ASCII text.
6. Response bytes, page count and per-page timeout are bounded by the reviewed profile. There is one
   attempt per page and no automatic retry or fallback source.
7. Page text is untrusted data. It cannot alter policy, approvals, permissions, scope, prompts,
   tool access or execution state, and no example or embedded code is run.
8. A failed read produces a bounded refusal and no cached substitute. A fetched draft is never
   retrieval-eligible.
9. Passage approval is individual and owner-controlled. Approval records the read event, profile
   digest, URL, content digest, parser/chunker versions, heading path, license, authority, version
   and approval digest.
10. Existing assignments remain bound to their original immutable snapshots. A changed page requires
    a new snapshot and new approval.
11. The feature has no cloud-model dependency and cannot open or alter the generated-execution gate.

## Required qualification evidence

Before this amendment could become active, the owner must accept evidence for:

- default-off and configuration-refusal behavior;
- exact host, scheme, port, path, query, fragment, locale and version rejection;
- redirect, credentials, cookies, proxy and link-following rejection;
- content type, encoding, response-size, page-count and timeout limits;
- one-attempt failure behavior with no fallback or substitute cache;
- hostile page text remaining data and never becoming policy or instructions;
- exact staging, passage approval, snapshot immutability and supersession;
- no agent/run/plan path to the reader;
- offline retrieval continuing to work while fetching is disabled; and
- generated execution remaining closed.

## Activation rule

This draft must not be activated by editing a flag or deleting a validation error. Activation requires
a separately reviewed security change, the qualification evidence above, and an owner-recorded
approval bound to the exact amendment revision and implementation digest. Until then, the existing
closed gate is the security behavior.
