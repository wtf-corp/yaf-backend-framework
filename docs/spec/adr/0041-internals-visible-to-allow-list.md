# ADR-0041 — An allow-list of the `InternalsVisibleTo` grants of YAF's packages

> **Status** Proposed; allow-list (decision 2) extended by ADR-0042
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0006, the sentence "`InternalsVisibleTo` names only the package's own test project" of its decision (Packages), its enforcement row "`InternalsVisibleTo` test" and its guidance line "Do not add `InternalsVisibleTo` for anything but the package's own test project"; the rest of 0006 stands

## Context

ADR-0006 decided that `InternalsVisibleTo` names only the package's own test project, enforced by a test that only the matching test assembly is named. That test was never written, and the rule no longer holds. From M3 to M6 the owner approved grants beyond the own test project, one plan at a time, each recorded as a note to `spec/01-repository-and-packages.md` §2.1 (2026-11-27, 2026-12-04, 2026-12-07):

- the internal `IExecutionContextScopeFactory` of `YAF.Application` is visible to YAF's own entry-point packages and to `YAF.Testing.Integration` (`spec/04-application.md` §7);
- two test projects reach internals of a package that is not theirs, because only they have what the test needs;
- `YAF.Http` grants `YAF.Testing.Integration` its internal `DispatchedRequest` endpoint metadata, for the authorization inventory suite (plan 0018, T52), a grant none of the notes listed.

The review of plan 0023 (#1253) found these exceptions recorded only in spec notes, unchecked and incomplete. Follow-up #1303 asked the owner how to resolve the conflict with ADR-0006. On 2026-12-08 the owner answered: a new ADR supersedes ADR-0006's rule with an explicit allow-list, enforced by the architecture test (plan 0024, decision log, Q1 and Q6).

## Drivers

- Internals stay internal to apps: no grant ever names an app or a third-party assembly.
- Every grant that exists is written down once, with its reason, and a machine checks the code against it.
- A new grant is a decision the owner sees, not a line slipped into a project file.
- The scope factory stays out of application code (`YAF4004`, `spec/04-application.md` §7).

## Options considered

| Option | For | Against |
|---|---|---|
| Keep ADR-0006's rule; list the exceptions in `01` §2.1 only | No new ADR | The ADR says one thing and the code another; spec notes were what #1253 found unchecked |
| Remove every grant beyond the own test project | ADR-0006 holds as written | The scope factory becomes public or needs another path into each entry point; two test suites lose PostgreSQL or the log scope; large redesign for no gain in safety |
| **An allow-list in this ADR, enforced by an architecture test** | Each grant named with its reason; a new one fails the build until the list changes | Every new grant needs an ADR change; the list must be kept in step |

## Decision

1. `InternalsVisibleTo` in a project under `src/` names only the package's own test project (`src/<Name>` → `tests/<Name>.Tests`), or a grant on the list below.
2. The allow-list of grants beyond the own test project:

   | Package | Grants internals to | Why |
   |---|---|---|
   | `YAF.Application` | `YAF.Testing.Integration` | The test host begins each request's execution-context scope (`04` §7; plan 0013, Q2) |
   | `YAF.Application` | `YAF.Http` | The HTTP entry point begins each request's scope (`04` §7; plan 0018, T11) |
   | `YAF.Application` | `YAF.Persistence.EfCore` | The sealer, the security-event writer, re-encryption and verification begin the scopes of background work (`04` §7; plan 0023, T19; plan 0024, Q6) |
   | `YAF.Application` | `YAF.Persistence.EfCore.PostgreSql` | The partition maintenance begins the system principal's scope (`04` §7; plan 0023, T49) |
   | `YAF.Application` | `Infrastructure.Tests` | The enrichment tests open the execution context's log scope (plan 0020, T25; #989) |
   | `YAF.Persistence.EfCore` | `Persistence.EfCore.PostgreSql.Tests` | The subject key store, the field protector and the sealer need PostgreSQL to be tested (plan 0023, deviation 12) |
   | `YAF.Http` | `YAF.Testing.Integration` | The authorization inventory suite reads the internal `DispatchedRequest` endpoint metadata (plan 0018, T52) |

3. No grant names an app, a sample, a template or a third-party assembly.
4. Adding, changing or removing a grant changes this list: a new ADR that supersedes this one in part, approved by the owner, in the same pull request as the project file and the test's expected set.

Spec: `spec/01-repository-and-packages.md` §2.1.

## Consequences

**Positive**

- The record and the code agree, and a test keeps them so.
- Each grant carries its reason; a reviewer can ask whether it is still needed.
- ADR-0006's intent holds for everything not on the list.

**Negative / costs**

- Each new grant costs an ADR and an owner's decision, even for a test-only need.
- The list lives in two places, this ADR and the test's expected set; a change touches both.
- Seven grants widen the internal surface each package must treat as a contract with another YAF assembly: renaming an internal member the grantee uses breaks the grantee's build.

## Enforcement

| Mechanism | What it checks |
|---|---|
| Architecture test `InternalsVisibleToTests` (`tests/Architecture.Tests`, plan 0024, T3) | Every `InternalsVisibleToAttribute` of each `YAF.*` assembly names the package's own test project or a grant on this list; every listed grant exists |
| Code owners | `docs/spec/` and `tests/Architecture.Tests` are guard files; a change to the list or the test is tier high |

## Guidance for agents

- Do not add `InternalsVisibleTo` for anything but the package's own test project or a grant this ADR lists.
- Never grant internals to an app, a sample, a template or a third-party assembly.
- When a test or a package seems to need another grant, stop and ask: prefer a public extension point or a test through the public surface; a new grant needs a new ADR the owner approves.
- A grant that is no longer needed is reported, not removed in passing: its removal changes this list (decision 4).

## Related

- ADR-0006 — repository structure and packaging; its `InternalsVisibleTo` rule is superseded in part by this ADR
- ADR-0001 — a changed decision is a new ADR
- `spec/01-repository-and-packages.md` §2.1, `spec/04-application.md` §7
- `specs/0024-m6-maintenance/plan.md` (Q1, Q6; T2, T3), #1303
