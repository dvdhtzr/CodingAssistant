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
turning that foundation into governed, version-aware expertise for Python, C#, JavaScript/ECMAScript and
Rust.

## Evidence

[`milestones/`](milestones) and [`qualification/`](qualification) are dated records of what was tested, where and with what result. They describe the code of their time, including files that no longer exist.

## History

Finished plans, trackers and design records are in [`archive/docs`](../archive/docs), under the same names. If a record mentions `docs/NAME.md` or `v2/docs/NAME.md` and it is not here, look there.
