# Hub-and-spoke coordination

The Engineering Floor uses a hub-and-spoke topology for agent communication.

- `ProductOwner` is the coordinator and the sole communication hub.
- `SolutionArchitect`, `TechnicalLead`, `SoftwareEngineer`, `LeadSoftwareEngineer`
  and `QaEngineer` are spokes.
- Explicit agent communications must have the Product Owner as either sender or
  recipient. Spoke-to-spoke communications are rejected by the domain boundary.
- The visualization shows this topology directly rather than presenting the six
  roles as peers.

Host-generated task assignment and completion receipts remain distinct from
agent communications. They are durable orchestration evidence, not an open
peer-chat channel. Future coordinator dispatch work should preserve the same
boundary when converting a spoke proposal into another spoke's assignment.
