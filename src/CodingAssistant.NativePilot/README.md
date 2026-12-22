# Native execution pilot

This project holds the closed native execution pilot. It prepared, recorded and recovered single supervised runs of generated programs in a container. It is kept because it is qualified evidence and the starting point for any later execution work.

**It cannot be started from the application.** The execution gate is closed. No API route, screen or background job reaches this code, and moving it here did not open anything.

The application uses two things from it, both in `NativePilotServices`:

- `AddNativePilotEvidence` registers read-only checks of saved pilot records, so the Delivery screen can show them as history.
- `RecoverNativePilotAsync` runs at startup. It marks pilot work left open by an earlier process as interrupted and never replays it.

## Rules

- Only the Host may reference this project. `ArchitectureTests` enforces that.
- The files keep the `CodingAssistant.Infrastructure` namespaces they were qualified under.
- Database rows, their mappings and the migrations stay in `CodingAssistant.Infrastructure`, so the database does not depend on this project.
- A qualification plan pins the hash of both this assembly and `CodingAssistant.Infrastructure`. Keep both pins.
- Opening execution needs the owner's approval and everything in `docs/EXECUTION_PROMOTION_REQUIREMENTS.md`.
