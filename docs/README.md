# Documents

Start with the [README](../README.md) to run and test the application.

| To learn | Read |
|---|---|
| Where the project stands | [Current status](CURRENT_HANDOFF.md) |
| What comes next | [Roadmap](ROADMAP.md) |
| How the code is organized | [Architecture](ARCHITECTURE.md), [code conventions](architecture/CODE_CONVENTIONS.md) |
| What must stay true for security | [Security](SECURITY.md), [execution promotion requirements](EXECUTION_PROMOTION_REQUIREMENTS.md), [architecture extension A1](ARCHITECTURE_EXTENSION_A1.md) |
| How agents may communicate | [Hub-and-spoke coordination](HUB_SPOKE_COORDINATION.md) |
| What is stored and logged | [Privacy and retention](PRIVACY_AND_RETENTION.md), [logging](LOGGING.md), [Observatory key lifecycle](OBSERVATORY_KEY_LIFECYCLE.md) |
| How to validate a change | [Local validation](LOCAL_VALIDATION.md), [Windows acceptance](WINDOWS_ACCEPTANCE.md) |

The `AEI_*` files belong to the [AEI roadmap](AEI_ROADMAP.md), which is planned work.

The [documentation knowledge plan](DOCUMENTATION_KNOWLEDGE_PLAN.md) is also planned work: how agents
would read official language documentation, and the decisions the owner made about it.

The [RAG language-expert roadmap](RAG_LANGUAGE_EXPERT_ROADMAP.md) is the staged implementation plan for
turning that foundation into governed, version-aware expertise for Python, C#, JavaScript/ECMAScript,
Rust and TypeScript.

The [offline documentation acquisition design](DOCUMENTATION_OFFLINE_FETCH_DESIGN.md) is a non-authorizing
design draft for a future owner-controlled fetch path. It does not enable network access.

The [fetch security amendment draft](DOCUMENTATION_FETCH_SECURITY_AMENDMENT_DRAFT.md) is proposed
security wording for separate owner review; it is not active policy.

The [Unity framework roadmap](UNITY_FRAMEWORK_ROADMAP.md) records the approved scope and staged,
non-authorizing plan for adding Unity expertise over the existing C# and RAG foundations. It does
not enable Unity execution.

The [Unity runtime qualification plan](UNITY_RUNTIME_QUALIFICATION_PLAN.md) and its [security
amendment draft](UNITY_RUNTIME_QUALIFICATION_SECURITY_AMENDMENT_DRAFT.md) are owner-approved
design-only documents. They do not enable a Unity runtime or generated-code execution.

The [trusted-fixture qualification runbook](UNITY_TRUSTED_FIXTURE_QUALIFICATION_RUNBOOK.md) is the
owner-approved owner-host U8 procedure draft. It is not evidence that U8 has run and does not
authorize execution.

The [U7 approval record](UNITY_U7_APPROVAL_RECORD.md) binds the exact approved document hashes and
records the explicit boundary: design progression only.

U8 currently contains only a metadata-only admission contract and refusal tests. It does not start
Unity, create a guest, fetch packages or authorize generated-code execution.

## Evidence

[`milestones/`](milestones) and [`qualification/`](qualification) are dated records of what was tested, where and with what result. They describe the code of their time, including files that no longer exist.

## History

Finished plans, trackers and design records are in [`archive/docs`](../archive/docs), under the same names. If a record mentions `docs/NAME.md` or `v2/docs/NAME.md` and it is not here, look there.
