# ADR-0038 — Options are bound at run time inside the registration helper

> **Status** Proposed
> **Date** 2026-12
> **Deciders** maintainers
> **Supersedes** in part: 0017, decision 2, its sentence "Binding uses the configuration binding generator"; the rest of decision 2 stands

## Context

ADR-0017 decision 2 registers every options class through one helper, `AddYafOptions<T>("Section")`, which binds, validates with a source-generated `[OptionsValidator]` validator and validates on start, and says "Binding uses the configuration binding generator". Its driver is "No reflection-based binding at startup; binding mistakes surface at build time". `spec/10-configuration.md` §1 rules 2 and 8 say the same.

The configuration binding generator replaces the calls to `Bind`, `Get`, `BindConfiguration` and the like through C# interceptors at each call site, and needs the target type at that site. Inside `AddYafOptions<T>` the type is a type parameter, so the generator cannot intercept the call (SYSLIB1104, "The generator cannot determine the target configuration type"). The call shape of decision 2 and generated binding cannot both hold (`specs/0020-configuration-observability/research.md` §3). M5 builds the helper (plan 0020, T5), so the choice is needed now.

## Drivers

1. Every options class is registered, bound and validated the same way, and an invalid value fails startup naming its key (ADR-0017 decisions 2 and 3).
2. One call shape in the spec, ADR-0017, the `yaf-configuration` skill and the templates to come.
3. Validation stays source generated, and the helper refuses an options class without its generated validator.
4. Binding mistakes are found as early as possible.

## Options considered

| Option | For | Against |
|---|---|---|
| **A — keep `AddYafOptions<T>("Section")` and bind with the configuration binder at run time** (chosen) | The call shape of the spec, ADR-0017 and the skill stays; one argument; validators stay generated | Binding uses reflection, once at startup; a value that does not convert is found when the host starts, not when it builds |
| B — `AddYafOptions<T>(section, bind)`, with a lambda at the call site that the generator intercepts | Binding stays generated; mistakes in the call surface at build time | A second argument on every registration, the same in each; changes the call shape in the spec, ADR-0017, the skill and the templates; a call site that passes a lambda which binds nothing compiles |
| C — bind by hand through the configuration's indexer, as M3 and M4 do | No reflection, no package | A hand-written reader per options class, multiplied by nested objects and lists (`Auth:Jwt:Providers`); against ADR-0017's one helper |

## Decision

1. `AddYafOptions<T>("Section")` keeps its call shape and binds the section with the configuration binder (`Microsoft.Extensions.Options.ConfigurationExtensions`) at run time, once at startup.
2. A value that does not convert fails startup naming its key, reported with the other startup failures (ADR-0017 decision 3).
3. Validators stay source generated: the helper registers the one `[OptionsValidator]` validator of `T` in its assembly and refuses none or several.
4. ADR-0017 decision 2 is superseded only in its sentence on binding; ADR-0017 is not edited beyond its status line. `spec/10-configuration.md` §1 rule 8 is amended by plan 0020, T4.

## Consequences

**Positive**

- One call shape everywhere; registering an options class stays one line.
- Nested objects and lists bind without a reader per class.
- The validator is found by its attribute, so a missing one fails at registration.

**Negative / costs**

- ADR-0017's driver "No reflection-based binding at startup; binding mistakes surface at build time" is given up for binding: binding errors show at startup, not at build time.
- Binding uses reflection once per options class at startup. Native AOT and trimming are a goal for `YAF.Core` only (ADR-0003), which does not bind options.
- When the binding generator learns to bind through a generic helper, this choice should be revisited.

## Enforcement

| Mechanism | What it checks |
|---|---|
| `tests/Application.Tests`, `YafOptionsTests` (plan 0020, T5) | The helper binds the section and validates on start; it refuses an options class with no generated validator or with two |
| Options tests of each package (plan 0020, T10, T28, T32, T33) | A value that does not convert fails startup naming the key, as an invalid value does |
| `StartupChecksTests` (plan 0020, T6) | Binding failures are reported together with the other startup failures |
| Review | That no options class is bound outside the helper |

## Guidance for agents

- Register every options class with `AddYafOptions<T>("Section")`; do not bind it by hand or add a second binding path.
- Give every options class its `[OptionsValidator]` validator; a value that cannot be bound is a startup failure, not a default.
- Do not add a lambda or a second argument to the helper to bring back generated binding; that is option B, which needs a new ADR.

## Related

- ADR-0017 — configuration; the binding sentence of its decision 2 is superseded by this ADR
- ADR-0003 — technology stack and dependency policy (Native AOT and trimming)
- `spec/10-configuration.md` §1 rules 2 and 8
- `specs/0020-configuration-observability/plan.md` (Q4, answered (a) by the owner on 2026-12-05; T5), `specs/0020-configuration-observability/research.md` §3
