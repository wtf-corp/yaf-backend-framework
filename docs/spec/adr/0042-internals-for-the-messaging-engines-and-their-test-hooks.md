# ADR-0042 — Internals for the messaging engines and their test hooks

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0041, its allow-list (decision 2), which this ADR extends by two rows; the rest of 0041 stands

## Context

ADR-0041 lists every grant of internals beyond a package's own test project, and decision 4 says a new grant is a new ADR in the same pull request as the project file and the test's expected set. M7 needs two (`specs/0027-messaging-core/plan.md`, deviation 5):

- The consumer runtime and the outbox relay are entry points in `YAF.Infrastructure` (`spec/01-repository-and-packages.md` §2.1). An entry point begins its execution context through the internal `IExecutionContextScopeFactory` of `YAF.Application`, which `spec/04-application.md` §7 makes visible to "YAF's own entry-point packages", and runs the reduced pipeline, which is internal to the framework (`04` §6). `YAF.Infrastructure` is not on ADR-0041's list. Plan 0027, Q2, recommends option (a), this grant.
- The test hooks of the in-memory transport and the consumer runtime (delivering an event to a host, reading what it published, waiting for idle, redelivering, running a request as a consumer would) are internal members of `YAF.Infrastructure`. On 2026-12-09 the owner chose that they stay internal and that `YAF.Testing.Integration` reach them through a grant of internals, not through public test hooks (plan 0027, answer to Q10).

ADR-0041 does not say what a grant protects against. YAF's assemblies are not strong-named, so a grant matches any assembly with the grantee's simple name. The consumer probe runs any delegate as the system principal under any tenant, which makes that limit worth writing down.

## Drivers

- The engines follow `04` §7: they begin contexts the way the other entry points do, and application code still cannot (`YAF4004`).
- The test hooks stay out of the public surface (owner's answer to Q10).
- The engines live where `01` §2.1 puts them; a broker adapter does not depend on the store.
- The record says honestly what a grant of internals does and does not keep out.

## Options considered

| Option | For | Against |
|---|---|---|
| **Two more rows on the allow-list** | `04` §7 already names entry-point packages; `YAF4004` already exempts `YAF.Infrastructure`; the hooks stay internal | Two more internal contracts between assemblies; still no boundary against a forged assembly |
| The runtime and the relay live in `YAF.Persistence.EfCore`, which has the grant (Q2 b) | No new grant for the engines | Departs from `01` §2.1; a broker adapter would depend on the store; the test hooks would still need a grant |
| The scope factory, the reduced pipeline and the test hooks become public (Q2 c; Q10 ii a) | No grant at all | Application code could create execution contexts and run any delegate as the system principal; the owner chose the narrower form |
| Strong-name YAF's assemblies so that each grant names a public key | A grant would match only YAF's own build | A new signing key to hold and rotate, a change to every grant and package; not needed for what the grants are for (below) |

## Decision

1. ADR-0041's allow-list gains two rows:

   | Package | Grants internals to | Why |
   |---|---|---|
   | `YAF.Application` | `YAF.Infrastructure` | The consumer runtime and the outbox relay, and from M8 the job runner and the cron trigger, begin the scopes of asynchronous work and run the reduced pipeline (`04` §6–7; plan 0027, Q2) |
   | `YAF.Infrastructure` | `YAF.Testing.Integration` | The test factory and the security pack deliver events to a host, read what it published and run a request as a consumer would, through the internal hooks of the in-memory transport and the consumer runtime (plan 0027, owner's answer to Q10) |

2. The limit of every grant on the list, ADR-0041's and these: YAF's assemblies are not strong-named, so `InternalsVisibleTo` matches any assembly of that simple name. The grants keep honest code from the internals; they are not a security boundary against a process that loads a forged assembly. A process that can load arbitrary assemblies can call any internal member by reflection anyway.
3. Each project file names its grant with a comment citing this ADR.

Spec: `spec/01-repository-and-packages.md` §2.1, `spec/04-application.md` §6–7.

## Consequences

**Positive**

- The engines begin execution contexts the same way as the HTTP entry point and the test host; no new public surface.
- Tests reach the transport's and the runtime's hooks; apps cannot name them.
- The list now says what a grant is worth.

**Negative / costs**

- Nine grants; renaming an internal member a grantee uses breaks the grantee's build.
- `YAF.Infrastructure` can reach every internal of `YAF.Application`, not only the scope factory and the pipeline.
- Anything named `YAF.Testing.Integration` sees the consumer probe, which runs a delegate as the system principal under any tenant. That is accepted because the grants are no security boundary (decision 2).

## Enforcement

| Mechanism | What it checks |
|---|---|
| Architecture test `InternalsVisibleToTests` (`tests/Architecture.Tests`) | Its expected set holds ADR-0041's rows and these two; every grant of a `YAF.*` assembly is its own test project or on the set, and every listed grant exists |
| Analyzer `YAF4004` | Application code still does not use the scope factory; unchanged |
| Code owners | `docs/spec/` and `tests/Architecture.Tests` are guard files; a change to the list or the test is tier high |
| Review | That a grant is used only for what its row says |

## Guidance for agents

- Use the scope factory and the reduced pipeline from `YAF.Infrastructure` only in an engine that is an entry point (`04` §7).
- Keep the test hooks internal; do not add a public member to reach them.
- Do not treat a grant of internals as a security control; a check that must hold against hostile code belongs elsewhere.
- Any further grant still follows ADR-0041 decision 4.

## Related

- ADR-0041 — the allow-list this ADR extends
- ADR-0006 — repository structure and packaging
- `spec/01-repository-and-packages.md` §2.1, `spec/04-application.md` §6–7
- `specs/0027-messaging-core/plan.md` (Q2, Q10, deviation 5; T2)
