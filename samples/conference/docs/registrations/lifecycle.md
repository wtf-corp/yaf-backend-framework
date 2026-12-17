# Registrations — the lifecycle of a registration

A registration is submitted `Pending`. Catalog's answer confirms or rejects it; it is cancelled when no answer comes in time or when its session is cancelled. A confirmed registration can still be cancelled; a rejected or cancelled one is final. A rejected or cancelled registration keeps the code of why.

The diagram is the export of `Registration.Lifecycle` (`src/Services/Registrations/Domain/Registrations/Registration.cs`), written by `ToMermaid()`. The test `RegistrationTests.Lifecycle_MermaidExport_MatchesTheCommittedDiagram` fails when the two differ: change the definition, then paste its export here.

```mermaid
stateDiagram-v2
    Pending --> Confirmed: Confirm
    Pending --> Rejected: Reject
    Pending --> Cancelled: Cancel
    Confirmed --> Cancelled: Cancel
```

Any other trigger is refused with `registrations.registration.transition_not_allowed` and leaves the registration as it was.
