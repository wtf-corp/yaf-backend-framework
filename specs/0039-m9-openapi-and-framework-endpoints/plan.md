# 0039 — M9, second part: OpenAPI, API versions and the framework endpoints: plan

**Spec** `specs/0000-framework/` (here `docs/spec/`): `08` §3 row "Routes", §4, §5 and §7 items 2, 4, 5 and 6; `06` §3.1; `07` §1.1; `09` §9; `10` §2; ADR-0003, ADR-0014, ADR-0048 decision 7. Also #2263, #2011 and follow-up issue #2337 of plans 0041 and 0042. No `spec.md`: this is work of the initial build (`specs/AGENTS.md` rule 2) · **Status** Draft · **Model** Opus

## Approach

Plan 0038 split M9 in three: it built the HTTP pipeline, this plan builds what describes and operates an API, and plan 0040 takes outbound calls, resilience, feature flags, the sample's M9 rows, the HTTP articles and the skill. The owner asked on 2027-01-02 for this plan, and to triage #2337, perhaps into it. 49 tickets:

1. **Follow-ups of #2337 (T1–T10).** The two flaky tests come first and depend on nothing. The cause of each was reproduced (research §7), so their tickets remove it and keep the strict assertions. Two correctness items start with the failing test. Then missing tests, docs and messages.
2. **Decisions, policy and pins (T11–T14).** ADR-0049 records the new dependencies and how the document is made. Nothing that uses a new package starts before it is merged.
3. **Refused content types and methods (T15–T17, #2263).** T15 needs only Q10, so it can run while the ADR waits.
4. **The document (T18–T27, T32).** `AddApiDocs()` configures the platform's OpenAPI document and registers YAF's transformers. T18 registers one class per concern that changes nothing yet, in their final order, so that T19–T22 and T24–T27 each fill one file and run in parallel. T32 compares the documents of the two styles.
5. **Versions (T28–T30, T49).** `AddApiVersions` declares the major versions. A version is read from the route's segment `/api/v{n}/`, so both styles work the same and no endpoint declares it twice.
6. **Build-time document and UI (T31, T33–T35).** Generation runs with no background service. Scalar lives in a package of its own.
7. **Framework and admin endpoints (T36–T45).** `MapYafEndpoints()` maps `/errors`, `/capabilities`, `/notifications` and `/.well-known/yaf`. `MapYafAdminEndpoints()` is a separate call for the outbox and the jobs.
8. **The sample and CI (T46–T48).** Both services commit `openapi/v1.json`, and CI compares it after the build. Registrations' document is then the safety net for plan 0040, which moves that service to controllers.

**Out of scope:** everything plan 0040 holds (plan 0038, "What this plan does not build"). Nothing here needs it. Until plan 0040 writes the HTTP articles, the public types of this plan are documented by their XML docs, the configuration reference and the sample. The sample does not publish notifications here: its registration status stream is plan 0040's (`16` §2). `YAF.Http.Versioning`, for header and media-type versioning, stays a later package. Templates do not exist before M13.

**How the questions bind the tickets.** A ticket that follows a question says "per Qn" and is written for the recommendation. Another answer changes the ticket before the plan merges.

**Tiers.** The gates merge at the tier they compute, whatever a plan declares above it (decision log, 2027-01-02). So no ticket here counts on a raised tier. What the owner should decide is a question below. T15, T33 and T35 change how requests are refused or protected, and still merge by the gates: their design is in Q10, Q1 and Q13, and D5.

**Files read to decide:** in `src/Http/` the setup, builder, errors, options, security headers, exception handler, dispatched request metadata, tenant resolution, rate limiting and list query files; `ResponseTypeConvention.cs`, `YafRouteBuilderExtensions.cs`, `ResultHttpExtensions.cs`; `CapabilityProvider.cs`, `IErrorCatalogProvider.cs`, `IOutboxAdmin.cs`, `EfOutboxAdmin.cs`, `IJobAdmin.cs`, `StartupDiagnostics.cs`, `EfIdempotencyStore.cs`, `IdempotencyPurgeJob.cs`, `EfUnitOfWork{TContext}.cs`, `Backoff.cs`; the parity hosts and suite; the sample's two API projects; `tools/Compliance/`; `DependencyTests.cs`; `policy.json`, `plan-tier.mjs`, `automerge.mjs`, `ci.yml`.

### Where each item goes

Each item of #2337 was checked against e054458a. "Now" names the ticket.

| # | Item of #2337 | Checked at e054458a | Verdict |
|---|---|---|---|
| 1 | #2286: the sample's `RefusedToken_CountsASecurityEventAsync` is flaky | holds; cause reproduced: the shared clock expires the sealer's lease (research §7) | now: T2 |
| 2 | #2273: `NoPayload_IsInAnyAttribute` is flaky | holds; cause reproduced: a jitter of 0 ms lets the relay retry in the same cycle (research §7) | now: T1 |
| 3 | #2270: a unit of work that never uses the idempotency store might save a refused one's row | plausible from the code, not tested (research §8) | now: T3, failing test first |
| 4 | #2271: the purge waits for a running command and can reach the command timeout | plausible from the code, not tested (research §8) | now: T4, failing test first |
| 5 | #2267: no test that an untyped collection result is refused | holds: only an `object` result is tested | now: T5 |
| 6 | #2287: no test of YAF8001 on `ILogger<SomeRepository>` and `IDbContextFactory<…>` | holds; by the code the first is reported, and so is the second | now: T6 |
| 7 | #2296: `observability.md` says the idempotency metrics are not built | holds (line 9) | now: T7 |
| 8 | #2294: `testing.md`, two gaps | the second holds ("Testing it" names neither suite). The first is half true: line 281 names the generated `Redaction:Hmac:Key`, not the encryption keys | now: T7 |
| 9 | #2276: the remarks of `AddCors` do not say that `*` must be the only entry | holds | now: T8 |
| 10 | #2274: the comment at `RateLimitingSetup.cs`, line 129, and the out-of-range message | holds: the message starts with `RateLimiting:` and names `PerPrincipal.PermitsPerMinute` | now: T8 |
| 11 | #2274: the Compliance generator drops the space between two `<see cref>` | holds: whitespace between elements is lost when the XML file is loaded (`ConfigurationReference.cs`, line 189) | now: T9 |
| 12 | #2330: `AGENTS.md`, line 128, says "at once" | holds: the helper ends within 30 seconds | now: T10 |
| 13 | #2310, #2320: the gates do not know a plan's raised tier | holds | no ticket: the owner accepted it (decision log, 2027-01-02) |
| 14 | #2313: automatic merge cannot be armed on a pull request whose checks are all green | holds (research §9) | Q11; no ticket here under the recommendation |

Other issues this plan takes: #2263 (T15–T17), #2011 through ADR-0048 decision 7 (T11, T19).

### Alternatives rejected

| Alternative | Why not |
|---|---|
| T1, T2: retry the test, or accept more than one item | It hides the cause. Both tests are right; their set-up is not |
| T1: a fixed jitter in the relay for tests | A hook in product code for one test. One row per relay needs none |
| One ticket for all transformers | Far above the size limit, and nothing could run in parallel |
| Declare a version on each endpoint | The route already says it; two places can disagree |
| Put the framework endpoints into each service's document | An update of YAF would then change every service's committed document |
| T46: keep `private` handlers and repeat their comments with `.WithSummary` | The comment would exist twice |
| `Asp.Versioning` or Swashbuckle | `08` §3 and §5 exclude both |

## Affected packages

| Layer | Package / area | Change |
|---|---|---|
| Core | none | none |
| Domain | none | none |
| Application | `YAF.Application` | `ProducesErrorAttribute` (T23), the fingerprint port (T37), permission `yaf.operate` (T38), notifications (T40), the list of parked messages (T43) |
| Infrastructure | `YAF.Infrastructure` | The fingerprint (T37), the in-memory broadcaster (T41) |
| Persistence | `YAF.Persistence.EfCore`, `YAF.Persistence.EfCore.PostgreSql` | Rows of a refused unit of work (T3), the purge (T4), parked messages (T43) |
| Http | `YAF.Http`, `YAF.Http.Controllers`, `YAF.Http.MinimalApis` | Groups 3 to 7 |
| Adapters | `YAF.Http.Scalar` (new, per Q1) | The UI (T34, T35) |
| Testing (`Testing`, `Testing.Integration`) | `YAF.Testing.Integration` | Two parity cases (T17) |
| Analyzers | none | none; tests only (T6) |
| Sample | Catalog and Registrations | Documents, framework endpoints, UI (T46, T47) |
| Templates | none: none exist before M13 | none |
| Docs | `docs/spec/`, `docs/articles/`, `docs/reference/`, `AGENTS.md` | T7, T9–T12; the regenerated configuration reference (T9, T18, T36) |
| Tests | the test projects of the packages above, the parity app; new `Http.Scalar.Tests` | every code ticket |

## Public API, schema and error-code delta

- **Added**
  - `YAF.Http`: `YafHttpBuilder.AddApiDocs()` and `.AddApiVersions(…)`; `ApiDocsOptions`; `ApiVersionsBuilder`; `ApiDocsPagePolicy`, the metadata that gives a documentation page its own content security policy; `YafEndpointExtensions.MapYafEndpoints()`; `YafAdminEndpointExtensions.MapYafAdminEndpoints()`; `HttpOptions.AnonymousCapabilities`; `HttpErrors.UnsupportedMediaType` and `.MethodNotAllowed` (per Q10).
  - `YAF.Http.Scalar`: `YafScalarExtensions.MapYafScalar()`.
  - `YAF.Application`: `ProducesErrorAttribute`, `IConfigurationFingerprint`, `INotificationBroadcaster`, `Notification`, `IOutboxAdmin.ListParkedAsync`, `ParkedMessage`.
  - `YAF.Persistence.EfCore`: `IIdempotencyStatements.DeleteExpiredAsync`.
  - `YAF.Testing.Integration`: `HttpParity<,>.AnUnsupportedContentTypeIs415()` and `.AWrongMethodIs405()`.
- **Changed**
  - A request with a content type or method the endpoint does not accept answers `415` or `405` with a code (T15, T16).
  - `IOutboxAdmin` and `IIdempotencyStatements` get a member, which breaks an implementation outside YAF.
- **Removed** none.

Breaking: only for an app's own implementation of the two interfaces. Nothing is released before `1.0.0`; T4 and T43 carry `!` and the footer.
New dependencies: three, per Q1 to Q3 and ADR-0049. `Microsoft.AspNetCore.OpenApi` is in ADR-0003's row already and gets its pin.

```factory:delta
{
  "publicApi": [
    "YAF.Http.YafHttpBuilder.AddApiDocs*",
    "YAF.Http.YafHttpBuilder.AddApiVersions*",
    "YAF.Http.ApiDocs.ApiDocsOptions*",
    "YAF.Http.ApiDocs.ApiDocsPagePolicy*",
    "YAF.Http.ApiVersions.ApiVersionsBuilder*",
    "YAF.Http.YafEndpointExtensions*",
    "static YAF.Http.YafEndpointExtensions*",
    "YAF.Http.YafAdminEndpointExtensions*",
    "static YAF.Http.YafAdminEndpointExtensions*",
    "YAF.Http.HttpOptions.AnonymousCapabilities*",
    "static readonly YAF.Http.HttpErrors.UnsupportedMediaType*",
    "static readonly YAF.Http.HttpErrors.MethodNotAllowed*",
    "YAF.Http.Scalar.YafScalarExtensions*",
    "static YAF.Http.Scalar.YafScalarExtensions*",
    "YAF.Application.Errors.ProducesErrorAttribute*",
    "YAF.Application.Configuration.IConfigurationFingerprint*",
    "YAF.Application.Notifications.INotificationBroadcaster*",
    "YAF.Application.Notifications.Notification*",
    "static YAF.Application.Notifications.Notification*",
    "override YAF.Application.Notifications.Notification*",
    "YAF.Application.Messaging.IOutboxAdmin.ListParkedAsync*",
    "YAF.Application.Messaging.ParkedMessage*",
    "static YAF.Application.Messaging.ParkedMessage*",
    "override YAF.Application.Messaging.ParkedMessage*",
    "YAF.Persistence.EfCore.Idempotency.IIdempotencyStatements.DeleteExpiredAsync*",
    "YAF.Testing.Integration.Http.HttpParity<TEntryPoint, TDbContext>.AnUnsupportedContentTypeIs415*",
    "YAF.Testing.Integration.Http.HttpParity<TEntryPoint, TDbContext>.AWrongMethodIs405*"
  ],
  "schema": [],
  "errorCodes": ["core.request.unsupported_media_type", "core.request.method_not_allowed"],
  "contracts": [],
  "configuration": ["ApiDocs:*", "Http:AnonymousCapabilities"],
  "telemetry": [],
  "dependencies": [
    "Microsoft.AspNetCore.OpenApi@11.0.1",
    "Microsoft.Extensions.ApiDescription.Server@11.0.1",
    "Scalar.AspNetCore@3.6.0"
  ],
  "editorconfig": []
}
```

## Schema and migration plan

None. T4 and T43 change statements, not tables.

## Design notes

What several tickets share.

- **Access in the document.** `RequiresPermission` on the request gives the security requirement and `x-yaf-permission`, `UserScoped` the security requirement only, `AllowAnonymousRequest` an empty requirement. The transformers read the `DispatchedRequest` metadata, never ASP.NET Core's `IAuthorizeData`, which a `[UserScoped]` endpoint does not have.
- **The framework's endpoints are in no document** (`ExcludeFromDescription`), and the admin endpoints neither.
- **The document's text must not depend on the machine.** T27 joins the lines of every comment, gives both styles the same media types, and writes no server address.
- **Options.** `ApiDocs:Enabled` (unset: on in Development only), `ApiDocs:OpenApiVersion` (`3.1`, or `3.2`), `ApiDocs:ContentSecurityPolicy` (unset). The document is registered whether or not it is served, since the build needs it in every environment.
- **No document, no start.** `AddApiDocs()` without the app's own `AddOpenApi("v1")`, or a declared version without its document, fails the start and names the missing line (per Q3).
- **Admin requests act on the request's tenant.** Rows without a tenant are not reachable through these endpoints, as `IJobAdmin` documents for a caller without an elevation.

## Test strategy

| What must be true | Section | Ticket | Level | Test project |
|---|---|---|---|---|
| The two tests pass whatever the jitter and the other tests' clock do | #2337 | T1, T2 | unit; integration (Docker) | `Infrastructure.Tests`; Catalog `Api.IntegrationTests` |
| A refused unit of work leaves no idempotency row behind; the purge does not wait | `04` §6; `07` §3 | T3, T4 | integration (PostgreSQL) | `Persistence.EfCore.PostgreSql.Tests` |
| Untyped collections are refused; YAF8001 looks into `ILogger<>` and `IDbContextFactory<>` | `04` §6; `08` §2 | T5, T6 | unit | `Application.Tests`; `Analyzers.Tests` |
| The document is 3.1, and is served only when enabled | `08` §5 | T18 | integration (test host) | `Http.Tests` |
| Each transformer shows what `08` §5 lists; a changed marker changes the document | `08` §5, §7 item 2 | T19–T22, T24–T27 | integration (test host) | `Http.Tests` |
| Both styles give equivalent operations and identical schemas | `08` §7 item 4 | T32 | integration, approval | `Http.Parity.Tests` |
| Two versions, one document each, deprecation headers, in both styles | `08` §3, §7 item 5 | T28–T30, T49 | integration (test host) | `Http.Tests`; `Http.MinimalApis.Tests`; `Http.Controllers.Tests` |
| `YAF.Http` references neither `Asp.Versioning` nor a sanitizer | `08` §7 item 5 | T14 | architecture | `Architecture.Tests` |
| Generation starts no background service | `08` §5 | T31, T46 | integration | `Http.Tests`; the sample's build |
| The UI outside Development needs its policy; prefilled secrets fail the start | `08` §5, §7 item 6 | T33–T35 | integration (test host) | `Http.Tests`; `Http.Scalar.Tests` |
| Each framework endpoint has the access and content of `08` §4 | `08` §4; `09` §9 | T36, T39, T42 | integration (test host) | `Http.Tests` |
| An operator without the permission is refused; reasons are checked; another tenant's row is not found | `06` §3.1; `07` §1.1 | T38, T43–T45 | unit; integration | `Application.Tests`; `Persistence.EfCore.PostgreSql.Tests`; `Http.Tests` |
| A wrong content type or method has its status and code in both styles | #2263 | T15–T17 | integration | `Http.Tests`; `Http.Controllers.Tests`; `Http.Parity.Tests` |
| The committed documents match the build | `08` §5 | T46–T48 | build, CI | — |

T1, T2, T5, T6, T32 and T49 change tests only. Each is shown failing by a local break, which is reverted before the commit and named in the pull request.

## Risks and rollback

| Risk | Likelihood | Mitigation | Rollback |
|---|---|---|---|
| T3 or T4: the failing test does not fail | Medium | The ticket stops, says what was tried, and becomes a test of today's behaviour or is closed. No code changes without a failing test | — |
| T31 relies on the tool's assembly name and on starting the host | Medium | Both were observed for 11.0.1. If a later version differs, the app's build fails with the tool's timeout; nothing is wrong at run time | Turn `OpenApiGenerateDocuments` off; revert T31 |
| A provider factory the app installs itself meets T31's | Low | T31 acts only during generation and says so in its XML docs | Revert T31 |
| The committed document differs between Windows and the CI runner | Medium | T27 joins lines; T46's pull request runs the comparison once on Linux before T48 makes it required | Revert T48 |
| A build after a change in a referenced project keeps the old document | Medium | CI builds clean. T46 puts the command for a full rebuild in the sample's README | — |
| The size of the committed documents | Certain without T13 | T13 leaves them out of the count, as `17` §2 says (Q12); T46 and T47 wait for it | Revert T13 |
| T33 gives an endpoint a way to loosen its policy | Low | The type applies only to routes `MapYafScalar` or the app maps with it, and outside Development only with the configured value | Revert T33 |
| T39 tells an operator the fingerprint | Low | Only with the permission of Q8; the value holds no secret (`10` §3) | Revert T39 |
| T42 holds connections open | Medium | A bounded buffer per subscriber, its own end at shutdown, and the rate limit still applies to opening it | Revert T42 |
| T15 answers an anonymous caller `415` or `405` where the endpoint itself asks for a login | Certain | It tells no more than that the route exists; nothing of the app runs (Q10) | Revert T15 |

## Verification commands

Git Bash, repository root, on the ticket's branch; `BASE` is `origin/main`.

V1, every ticket: `git diff --name-only $BASE...HEAD` lists only the ticket's touches; `node docs/spec/factory/.github/factory/size.mjs $BASE HEAD` stays within 400 and near the estimate; `node .github/scripts/sync-references.mjs --check` and `node .github/scripts/validate-instructions.mjs` exit 0.

V2, every ticket that changes code, tests or XML docs of the solution, with Docker running, expected 0 errors, no warning, all tests passing:

    dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build --max-parallel-test-modules 1

V3, every ticket that changes an article (T7): every included file and region exists:

    for a in docs/articles/*.md; do
      grep -o '\[!code-[a-z]*\[\]([^)]*)' "$a" | sed 's/.*(\(.*\))/\1/' | while IFS='#' read -r file region; do
        test -f "docs/articles/$file" || { echo "$a: no file $file"; exit 1; }
        test -z "$region" || grep -q "#region $region" "docs/articles/$file" || { echo "$a: no region $region in $file"; exit 1; }
      done || exit 1
    done

V4, every ticket that changes options or their XML docs (T8, T9, T18, T36): `dotnet run --project tools/Compliance -c Release -- check` exits 0.

V5, from T46 on: after V2's build, `git status --porcelain -- 'samples/**/openapi/'` prints nothing.

The whole plan, on `main` after the last ticket: `node docs/spec/factory/.github/factory/exit-check.mjs specs/0039-m9-openapi-and-framework-endpoints/plan.md --post`.

```factory:exit
{
  "criteria": [
    {"text":"The full solution passes, one test project at a time","checks":["X2"]},
    {"text":"The two tests of #2337 that were flaky pass ten times in a row (T1, T2)","checks":["E1","E2"]},
    {"text":"The document, its transformers, versions, framework and admin endpoints pass their tests (T15, T18-T31, T33, T36-T45)","checks":["E3"]},
    {"text":"Both styles give equivalent documents and answers (T16, T17, T32)","checks":["E4"]},
    {"text":"Two versions work in both styles (T49)","checks":["E5"]},
    {"text":"The UI refuses a start without its policy or with prefilled secrets (T34, T35)","checks":["E6"]},
    {"text":"YAF.Http references neither an API versioning library nor a sanitizer (T14)","checks":["E7"]},
    {"text":"The committed OpenAPI documents are 3.1 and match the build (T46-T48)","checks":["D1"]},
    {"text":"Generated references are in sync","checks":["G1"]},
    {"text":"This plan still passes the plan gate's checks","checks":["PC"]}
  ],
  "checks": [
    {"id":"X2","title":"restore, build and all tests, with Docker","run":"dotnet restore YAF.slnx && dotnet build YAF.slnx -c Release --no-restore && dotnet test --solution YAF.slnx -c Release --no-build --max-parallel-test-modules 1","expect":0},
    {"id":"E1","title":"the relay's telemetry tests, ten times","run":"for i in 1 2 3 4 5 6 7 8 9 10; do dotnet test --project tests/Infrastructure.Tests -c Release --no-build --filter-query \"/*/*/OutboxRelayTelemetryTests/*\" || exit 1; done","expect":0},
    {"id":"E2","title":"the sample's telemetry tests, ten times","run":"for i in 1 2 3 4 5 6 7 8 9 10; do dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release --no-build --filter-query \"/*/*/TelemetryTests/*\" || exit 1; done","expect":0},
    {"id":"E3","title":"Http.Tests","run":"dotnet test --project tests/Http.Tests -c Release --no-build","expect":0},
    {"id":"E4","title":"the parity project","run":"dotnet test --project tests/Http.Parity.Tests -c Release --no-build","expect":0},
    {"id":"E5","title":"versions in both styles","run":"dotnet test --project tests/Http.MinimalApis.Tests -c Release --no-build --filter-query \"/*/*/ApiVersionTests/*\" && dotnet test --project tests/Http.Controllers.Tests -c Release --no-build --filter-query \"/*/*/ApiVersionTests/*\"","expect":0},
    {"id":"E6","title":"Http.Scalar.Tests","run":"dotnet test --project tests/Http.Scalar.Tests -c Release --no-build","expect":0},
    {"id":"E7","title":"Architecture.Tests","run":"dotnet test --project tests/Architecture.Tests -c Release --no-build","expect":0},
    {"id":"D1","title":"the committed documents","run":"grep -q '\"openapi\": \"3.1' samples/conference/src/Services/Catalog/Api/openapi/v1.json && grep -q '\"openapi\": \"3.1' samples/conference/src/Services/Registrations/Api/openapi/v1.json && test -z \"$(git status --porcelain -- 'samples/**/openapi/')\"","expect":0},
    {"id":"G1","title":"generated references","run":"dotnet run --project tools/Compliance -c Release -- check","expect":0},
    {"id":"PC","title":"plan-check of this plan","run":"node docs/spec/factory/.github/factory/plan-check.mjs specs/0039-m9-openapi-and-framework-endpoints/plan.md --base HEAD","expect":0}
  ]
}
```

## Owner's questions

All are open. The tickets are written for the recommendations.

| # | Question | Options | Recommendation | Tickets | Answer |
|---|---|---|---|---|---|
| Q1 | **Where does the Scalar UI live?** `08` §5 and ADR-0014 name Scalar as the UI. Its package is a third-party dependency (MIT, no dependencies of its own, 1.9 MB; research §1) | (a) A new adapter package `YAF.Http.Scalar`. (b) Inside `YAF.Http`: one call less for an app, but every service ships it, and ADR-0003's row for `YAF.Http` grows. (c) No UI from YAF: an app adds one itself, which deviates from `08` §5 | (a): hard rule 4 puts a vendor's library in its adapter, and a service without a UI does not carry it | T11, T14, T33–T35, T46, T47 | open |
| Q2 | **How is `openapi/v1.json` made during the build?** Microsoft's tool starts the whole host after the build. Today that times out for the sample (research §2) | (a) Microsoft's `Microsoft.Extensions.ApiDescription.Server`, and `AddApiDocs()` removes background services and startup checks while the tool runs. Tried with Catalog: it works, with no database. It relies on the tool's assembly name. (b) A test starts the app and compares the document with the committed file: no new package, but it is not made by the build, and each service needs the test. (c) A switch of our own, such as `--yaf-openapi`: more code to own | (a): it is what `08` §5 says, and it was shown to work | T11, T14, T31, T46–T48 | open |
| Q3 | **How do XML comments get into the document?** The platform's generator sees only calls of `AddOpenApi` in the app's own code, and skips private methods (research §3) | (a) The app writes `builder.Services.AddOpenApi("v1")` once per version and references the package; `AddApiDocs()` configures it and fails the start when it is missing; handlers become `internal`. (b) YAF reads the XML files itself: `AddApiDocs()` alone is enough and private handlers work, for about 250 lines of our own. (c) No comments, which deviates from `08` §5 | (a): one line per service, and no second copy of a platform feature | T11, T12, T18, T46, T47 | open |
| Q4 | **What does `[ProducesError]` name?** `08` §5 mentions the attribute; it does not exist yet | (a) Error kinds, `[ProducesError(ErrorKind.NotFound)]`, on the request type, for both styles. (b) Error codes: more precise, but a code is a string that nothing checks at build time | (a): the document needs the status, and the kind gives it. Codes can be added later | T23, T24 | open |
| Q5 | **How does the document show a `304`?** Plan 0038 left this open (its decision log, 2026-12-24) | (a) Derived: a `GET` whose response implements `IVersionedResponse` shows `ETag`, `If-None-Match` and `304`. (b) A new public result type that describes itself: every handler's return type changes | (a): nothing is declared twice | T25 | open |
| Q6 | **How does the document show a typed id, and may a public controller carry a raw `Guid`?** ADR-0048 decision 7 leaves both open | (a) A typed id is an inline `string` with format `uuid`, and `YAF2009` gets no exemption for controllers. (b) A named schema per id, such as `SessionId`: a client generator makes a type of it, but each id adds a schema. (c) As (a), with an exemption | (a): it is what travels. An API's own DTO already has the two ways `02` §3 allows, and no controller here needs more | T11, T19 | open |
| Q7 | **What does a notification carry, and who gets it?** The spec names the port and the endpoint only | (a) A tenant, an optional user, a type name and a few ids; a client then reads the resource, so its access is checked as always. It goes to every connected member of the tenant, or only to the named user. (b) A free payload: fewer requests, but personal data could be sent to people whose access nothing checks | (a) | T40–T42 | open |
| Q8 | **Who may use the admin endpoints and read the fingerprint?** Neither has a permission today | (a) One new built-in permission `yaf.operate`, privileged, and a separate call `MapYafAdminEndpoints()`, so that a service has them only when it asks. (b) One permission each for outbox, jobs and fingerprint. (c) The existing `yaf.cross-tenant`, which grants far more | (a) | T38, T39, T44, T45 | open |
| Q9 | **Add a list of parked messages to `IOutboxAdmin`?** It can release and discard by id, but nothing tells an operator the ids. Jobs have a list | (a) Yes: `ListParkedAsync(limit)` with id, type, attempts and times, never the payload or the broker's message. (b) No: the operator takes ids from logs or the database | (a) | T43, T44 | open |
| Q10 | **Unsupported content type (#2263), and wrong method.** Minimal APIs answer `401` or `403`, controllers a bare `415`. A wrong method answers `401` in the same way, also on an open endpoint (research §5) | Status: (a) `415` `core.request.unsupported_media_type` and `405` `core.request.method_not_allowed`. (b) `400` `core.request.malformed` for the content type. How: (i) YAF recognises routing's own refusal before authorization and answers it. An anonymous caller then sees `415` also on a protected endpoint. (ii) YAF removes the routing policy: authorization runs first, but it depends on the order of the app's calls, and two endpoints that differ only by content type break | (a) with (i). The codes say what is wrong, and no code of the app runs. ADR-0014 decision 3 takes the status from the error's kind, so T12 notes these two as exceptions. Controllers ask for the login first, and keep that | T12, T15–T17 | open |
| Q11 | **#2313: automatic merge cannot be armed once every check is green.** You then have to press the button | (a) A small plan of its own for the factory. (b) A ticket here. (c) Leave it | (a): it changes how pull requests merge, needs your push, and has nothing to do with HTTP | none here; under (b) one more | open |
| Q12 | **May the factory's policy leave `openapi/*.json` out of the size count?** `17` §2 says OpenAPI documents are excluded, but the pattern in `policy.json` is `*.openapi.json`, and the tool cannot write that name | (a) Add `**/openapi/*.json`. (b) Leave it: a pull request that changes the document much fails the size check and needs your `size-accepted` | (a). It changes the factory policy, so it is yours to decide | T13, T46, T47 | open |
| Q13 | **Who may read the document and the UI where they are switched on?** The spec does not say | (a) Anyone. They are off outside Development unless the service turns them on. (b) Outside Development only a signed-in caller: a browser cannot send the token for the page itself, so the UI would not open there | (a), with the remark that enabling it publishes the API's shape | T18, T34 | open |

## Research

[research.md](./research.md): §1 packages and licences (T11, T14); §2 the build-time tool (T31, T46); §3 what the platform's document lacks (T18–T27); §4 Scalar and its policy (T33–T35); §5 refused content types and methods (T15–T17); §6 deprecation headers (T29); §7 the flaky tests (T1, T2); §8 the correctness items (T3, T4); §9 automatic merge (Q11).

## Decision log

| Date | Decision | Reason | By |
|---|---|---|---|
| 2026-12-23 | M9 has three plans; this is the second, with the scope of `18-build-plan.md` §2 | Plan 0038 | Owner, 2026-12-23 |
| 2026-12-31 | #2263 is part of this plan | #2263 | Owner, 2026-12-31 |
| 2027-01-02 | Plan 0039 is written now, and #2337 is triaged, perhaps into it | The owner's request | Owner, 2027-01-02 |
| 2027-01-02 | A pull request whose plan declares a higher tier than the gates compute is not held: it merges by the gates, at the tier they compute (#2310, #2320) | The owner's answer. Consequence: declaring a tier above the floor does not bring a ticket to the owner, so no ticket here relies on it | Owner, 2027-01-02 |
| 2027-01-02 | The twelve items of #2337 that are not about the factory go into this plan | Each is small, and the flaky tests can fail any pull request of this plan | Planner; the owner confirms with the plan |
| 2027-01-02 | The version comes from the route's segment; an undeclared one fails the start; without `AddApiVersions` there is one document, `v1` | One source, the same in both styles | Planner |
| 2027-01-02 | Framework and admin endpoints are in no OpenAPI document | See "Alternatives rejected" | Planner |
| 2027-01-02 | The health endpoints stay the service's own mapping; the sample switches the rate limit off on them (T46, T47) | `08` §4 takes them from the service defaults, which are not built yet | Planner |
| 2027-01-02 | A subscriber's buffer holds 256 notifications and then drops the oldest; no configuration key | `08` §4 asks for a bound, not for a setting | Planner |
| 2027-01-02 | The purge skips rows a running command holds, with a new statement of the provider (T4) | A shorter timeout only fails earlier; the next run deletes what was skipped | Planner |

## Deviations from the specification

Each is recorded in a dated note by T12, in the words of the owner's answers. Under other answers this list changes.

| # | Section | What the plan does | Why |
|---|---|---|---|
| D1 | `08` §1 and §5 | The app calls `AddOpenApi("v1")` beside `AddApiDocs()` (per Q3) | The platform's comment generator sees only the app's own call |
| D2 | `08` §4 | `/notifications` is mapped only where an `INotificationBroadcaster` is registered | `YAF.Http` does not reference `YAF.Infrastructure` |
| D3 | `08` §3; ADR-0014 decision 3 | `415` and `405` have statuses of their own (per Q10) | No error kind stands for them |
| D4 | `06` §3.1 | `IOutboxAdmin` lists parked messages (per Q9) | An operator needs the ids |
| D5 | `08` §5 | Outside Development the UI's policy is the configured one; the relaxed default allows inline styles | Scalar sets inline styles (research §4) |

## Tickets

T4, T10–T14, T34, T38, T43 and T48 are tier high and wait for the owner's approving review: T4 and T43 are breaking, the others touch sensitive paths. **T48 changes `.github/workflows/`, so the owner pushes its branch.** T13 needs the `guard-change` label.

Chains, by shared file:

- `YafHttpBuilder.cs` and `PublicAPI.Unshipped.txt` of `YAF.Http`: T8 → T18, T15 → T18 → T28 → T33 → T36 → T44.
- `PublicAPI.Unshipped.txt` of `YAF.Application`: T23 → T37 → T40 → T43.
- The configuration reference: T9 → T18 → T36.
- `YafHttpExtensions.cs`: T15 → T29. `ApiDocsSetup.cs`: T18 → T30 → T31.
- `YafEndpointExtensions.cs`: T18 → T36 → T39 → T42. `YafAdminEndpointExtensions.cs`: T44 → T45.
- `DependencyTests.cs`: T14 → T34.

With no dependency: T1–T11, T13, T15, T23 and T38. Of these T11, T13, T15, T23 and T38 need an answer first (Q1–Q3 and Q6, Q12, Q10, Q4, Q8).

| Key | Title | Type | Area | Requirements | Depends on | Touches | Tier | Size | Failing test first | Verify |
|---|---|---|---|---|---|---|---|---|---|---|
| T1 | test(infrastructure): give each row of the payload test a relay of its own | test | infrastructure | #2337 (#2273); research §7; `12` §1 | — | `tests/Infrastructure.Tests/Messaging/OutboxRelayTelemetryTests.cs` | low | 60 | With `Backoff.Delay` returning zero as a local break, `NoPayload_IsInAnyAttribute` fails with 3 spans. It becomes two tests, `PublishedRow_HasNoPayloadInAnyAttribute` and `RefusedRow_HasNoPayloadInAnyAttribute`, each with one row and exactly one span: a refused row alone publishes nothing, so the relay does not claim again in that cycle. Both pass with the break and without it. The break is reverted. Look through the class's other tests for the same pattern; if one has it in another file, name it on the ticket and do not change it | `dotnet test --project tests/Infrastructure.Tests -c Release --filter-query "/*/*/OutboxRelayTelemetryTests/*"` passes ten times in a row; V2; V1 |
| T2 | test(sample): count the refused token on a host whose clock nobody advances | test | sample | #2337 (#2286); research §7; `12` §1 | — | `samples/conference/tests/Catalog/Api.IntegrationTests/Telemetry/TelemetryTests.cs` | low | 50 | As a local break, advance the shared clock by 31 seconds after the collector is created and wait until `elevation.ended` is recorded: `RefusedToken_CountsASecurityEventAsync` fails with two items. The test then starts a `CatalogApiHost` of its own, as `SealerStartTests` does, and keeps `ContainSingle`. No other test can advance that clock. The break on the shared clock no longer affects it | `dotnet test --project samples/conference/tests/Catalog/Api.IntegrationTests -c Release --filter-query "/*/*/TelemetryTests/*"` (Docker) passes ten times in a row; V2; V1 |
| T3 | fix(persistence): let go of the idempotency rows of a refused unit of work | fix | persistence | #2337 (#2270); research §8; `04` §6; `05` §5 | — | `src/Persistence.EfCore/UnitOfWork/EfUnitOfWork{TContext}.cs`, `src/Persistence.EfCore/Idempotency/EfIdempotencyStore.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Idempotency/IdempotencyRollbackTests.cs` | low | 90 | `NextUnitOfWorkWithoutTheStore_SavesNoRowOfARefusedOne`: in one scope, a unit of work stores a result and is then refused before its save; the next one only changes an aggregate and commits; `yaf_idempotency` is empty. Try each way a unit of work ends unsuccessfully: a failed result, an exception, a failed domain event handler. When a case fails, the unit of work detaches the idempotency rows its transaction left as added. **When none fails**, change no code: keep the cases as tests, say so on the ticket, and give it the type `test` | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --filter-query "/*/*/Idempotency*/*"` (Docker) passes; V2; V1 |
| T4 | fix(persistence)!: let the idempotency purge skip rows a running command holds | fix | persistence | #2337 (#2271); research §8; `04` §6; `07` §3 | — | `src/Persistence.EfCore/Idempotency/IIdempotencyStatements.cs`, `src/Persistence.EfCore/Idempotency/IdempotencyPurgeJob.cs`, `src/Persistence.EfCore/PublicAPI.Unshipped.txt`, `src/Persistence.EfCore.PostgreSql/Idempotency/PostgresIdempotencyStatements.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Idempotency/IdempotencyPurgeTests.cs`, `tests/Persistence.EfCore.Tests/Idempotency/IdempotencyModelTests.cs` | high | 130 | `Purge_WhileACommandHoldsAnExpiredRow_DeletesTheOthers`: a transaction deletes one of two expired rows and stays open; the purge runs with a command timeout of 2 seconds. Expected to fail with a timeout. `IIdempotencyStatements` gets `DeleteExpiredAsync`, which PostgreSQL implements with `FOR UPDATE SKIP LOCKED`; the job calls it. A second run after the transaction's rollback deletes the row that was left. The remarks of the job say so. **When the test does not fail**, change no code: keep it as a test and close the item on the ticket | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --filter-query "/*/*/IdempotencyPurgeTests/*"` (Docker) passes; V2; V1 |
| T5 | test(application): refuse an untyped collection as the result of an idempotent command | test | application | #2337 (#2267); `04` §6 | — | `tests/Application.Tests/Pipeline/IdempotencyMiddlewareTests.cs` | low | 30 | `Start_ResultWithAnUntypedCollection_FailsNamingIt`, for a result with an `IEnumerable` and one with an `ArrayList` member. Shown failing by a local break in `IdempotencyStartupCheck` that skips the element type `object`. If a case starts on today's code, that is a defect: stop with `needs-human` | `dotnet test --project tests/Application.Tests -c Release` passes; V2; V1 |
| T6 | test(analyzers): pin YAF8001 on ILogger and IDbContextFactory of a data type | test | analyzers | #2337 (#2287); `08` §2 | — | `tests/Analyzers.Tests/Endpoints/EndpointInjectionAnalyzerTests.cs` | low | 40 | Two lines more in `Analyzer_WrappedDataAccessType_IsReported`: `ILogger<SessionRepository>` and `IDbContextFactory<…>` of a context. Shown failing by a local break that ignores type arguments. They record today's rule. If a reviewer finds the report on `ILogger<>` unwanted, that is a question for the owner, not a change in this ticket | `dotnet test --project tests/Analyzers.Tests -c Release` passes; V2; V1 |
| T7 | docs(articles): correct the idempotency metrics and the security suites | docs | docs | #2337 (#2296, #2294) | — | `docs/articles/observability.md`, `docs/articles/testing.md` | low | 30 | Check first: `grep -c "metrics of retention and idempotency" docs/articles/observability.md` prints 1. The sentence then names only what is not built, and the two idempotency metrics join the list of built ones. In `testing.md`, "Startup guards" names every key the suite generates for a host, as `StartupGuards` sets them, and "Testing it" lists `TransportSecurity` and `Limits` | the same `grep` prints 0; `grep -A3 "^## Testing it" docs/articles/testing.md` names both suites; V3; V1 |
| T8 | fix(http): name the full key of a rate limit out of range, and say that * stands alone | fix | http | #2337 (#2274, #2276); `08` §6; `10` §1 | — | `src/Http/YafHttpBuilder.cs`, `src/Http/RateLimiting/RateLimitingSetup.cs`, `tests/Http.Tests/RateLimiting/RateLimitingTests.cs` | low | 60 | The two range tests of `RateLimitingTests` expect the key `RateLimiting:PerPrincipal:PermitsPerMinute` and both bounds in the one failure; fails: the message has `PerPrincipal.PermitsPerMinute`. The comment above the validator names both bounds. The remarks of `AddCors` say that `*` must be the only entry, in every environment | `dotnet test --project tests/Http.Tests -c Release` passes; V4; V2; V1 |
| T9 | fix(compliance): keep the space between two references in a generated summary | fix | tools | #2337 (#2274) | — | `tools/Compliance/ConfigurationReference.cs`, `tests/Compliance.Tests/ConfigurationReferenceTests.cs`, `docs/reference/configuration-reference.md` | low | 40 | `Summary_TwoAdjacentReferences_KeepsTheSpace`; fails: the two names stand together. The XML file is loaded with its whitespace. The reference is regenerated; its diff holds only added spaces | `dotnet test --project tests/Compliance.Tests -c Release` passes; V4; V2; V1 |
| T10 | docs(agents): say that stopping the keep-awake hold takes up to 30 seconds | docs | agents | #2337 (#2330) | — | `AGENTS.md` | high | 5 | Check first: `grep -c "ends it at once" AGENTS.md` prints 1. The sentence then says "within 30 seconds", as the helper does | the same `grep` prints 0; V1 |
| T11 | docs(adr): add ADR-0049 for API documentation and its dependencies | docs | adr | Q1, Q2, Q3, Q6; ADR-0003; ADR-0006; ADR-0014 decision 7; ADR-0048 decision 7; #2011; research §1–§4 | — | `docs/spec/adr/0049-api-documentation-and-its-dependencies.md`, `docs/spec/adr/0003-technology-stack-and-dependency-policy.md`, `docs/spec/adr/0006-repository-structure-and-packaging.md`, `docs/spec/adr/0014-http-adapters.md`, `docs/spec/adr/0048-typed-ids-inside-a-service-plain-guids-between-services.md`, `docs/spec/adr/README.md` | high | 200 | Check first: `ls docs/spec/adr/0049-*` finds nothing. The record states the owner's answers with their date: the Scalar adapter, the build tool and how generation is kept from starting background work, the app's own `AddOpenApi`, and how a typed id is shown. Each of the four older records gets a dated note that points to it. Closes the open part of #2011 | `ls docs/spec/adr/0049-*` finds one file; `grep -l "ADR-0049" docs/spec/adr/0003-* docs/spec/adr/0006-* docs/spec/adr/0014-* docs/spec/adr/0048-*` lists four; V1 |
| T12 | docs(specs): record plan 0039's answers and deviations | docs | specs | Q1–Q10, Q13; D1–D5 | T11 | `docs/spec/spec/04-application.md`, `docs/spec/spec/06-messaging.md`, `docs/spec/spec/08-http.md`, `docs/spec/spec/09-security.md`, `docs/spec/spec/10-configuration.md` | high | 120 | Check first: `grep -c "0039-m9-openapi" docs/spec/spec/08-http.md` prints 0. Dated notes: `08` §1, §3, §4 and §5 (D1–D3, D5, the admin endpoints, who may read the document); `04` §9 (the notification); `06` §3.1 (the list); `09` §9 (the permission for the fingerprint); `10` §2 (`ApiDocs`, `Http:AnonymousCapabilities`) | `for f in 04-application 06-messaging 08-http 09-security 10-configuration; do grep -q "0039-m9-openapi" docs/spec/spec/$f.md \|\| exit 1; done` exits 0; V1 |
| T13 | chore(factory): leave committed OpenAPI documents out of the size count | chore | factory | Q12; `17` §2 | — | `docs/spec/factory/.github/factory/policy.json`, `docs/spec/factory/.github/factory/tests/size.test.mjs` | high | 20 | A case in `size.test.mjs` with the real policy: 2000 changed lines in `samples/x/openapi/v1.json` count as 0; fails: 2000. `size.exclude` gets `**/openapi/*.json`. Only after the owner's yes to Q12 | `node --test docs/spec/factory/.github/factory/tests/size.test.mjs` passes; V1 |
| T14 | build: pin the OpenAPI packages and allow what they bring | build | build | Q1, Q2; ADR-0003; `08` §7 item 5; research §1 | T11 | `Directory.Packages.props`, `tests/Architecture.Tests/DependencyTests.cs` | high | 50 | `DependencyTests` gets a case that the allow-list of `YAF.Http` takes `Microsoft.OpenApi`, which comes with its OpenAPI package; fails: refused. A second case names `Asp.Versioning.Http` and `HtmlSanitizer` and stays refused. Three pins, exactly as the delta declares them | `dotnet test --project tests/Architecture.Tests -c Release` passes; V2; V1 |
| T15 | fix(http): answer an unsupported content type and a wrong method as what they are | fix | http | #2263; Q10; `08` §3; research §5 | — | `src/Http/Pipeline/RejectedRequestMiddleware.cs`, `src/Http/YafHttpExtensions.cs`, `src/Http/HttpErrors.cs`, `src/Http/PublicAPI.Unshipped.txt`, `tests/Http.Tests/Pipeline/RejectedRequestTests.cs`, `samples/conference/tests/Catalog/Application.Tests/errors.approved.txt`, `samples/conference/tests/Registrations/Application.Tests/errors.approved.txt` | medium | 200 | `RejectedRequestTests.TextBodyOnAnOpenEndpoint_Is415WithItsCode`; fails: `401`. Also with a token on a protected endpoint, for a form body, and `DELETE` on a `GET` endpoint: `405` with its code and `Allow`. Just before authorization the step takes an endpoint that routing made itself: not a `RouteEndpoint`, without metadata. It runs it, and writes the problem for `415` and `405` only. Kept: an unknown path is `401`, and an app's own endpoint without a declaration is refused as before, with a test for each | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T16 | fix(http): give a controller's 415 the same problem | fix | http | #2263; Q10; research §5 | T15 | `src/Http.Controllers/YafControllerServiceCollectionExtensions.cs`, `src/Http.Controllers/UnsupportedContentTypeFactory.cs`, `tests/Http.Controllers.Tests/UnsupportedContentTypeTests.cs` | low | 90 | `UnsupportedContentTypeTests.TextBody_Is415WithItsCode`; fails: MVC's document without a code. Other bare status results of an action keep MVC's answer. Without a token a protected action still answers `401` | `dotnet test --project tests/Http.Controllers.Tests -c Release` passes; V2; V1 |
| T17 | feat(testing): check refused content types and methods in the parity suite | feat | testing | #2263; `08` §7 item 1; `15` §6 | T16 | `src/Testing.Integration/Http/HttpParity{TEntryPoint,TDbContext}.Json.cs`, `src/Testing.Integration/PublicAPI.Unshipped.txt`, `tests/Http.Parity.Tests/MinimalApisParity.cs`, `tests/Http.Parity.Tests/ControllersParity.cs` | medium | 80 | Two cases of the suite, `AnUnsupportedContentTypeIs415` and `AWrongMethodIs405`, sent with a token; the forwarding test fails until both hosts run them. Shown failing by a local break that takes T15's step out of the pipeline | `dotnet test --project tests/Http.Parity.Tests -c Release` (Docker) passes; V2; V1 |
| T18 | feat(http): add AddApiDocs, which serves a pinned OpenAPI document | feat | http | `08` §5; `10` §2; Q3, Q13; research §3 | T8, T9, T14, T15 | `src/Http/Http.csproj`, `src/Http/YafHttpBuilder.cs`, `src/Http/YafEndpointExtensions.cs`, `src/Http/PublicAPI.Unshipped.txt`, `src/Http/ApiDocs/ApiDocsOptions.cs`, `src/Http/ApiDocs/ApiDocsSetup.cs`, `src/Http/ApiDocs/SchemaTransformer.cs`, `src/Http/ApiDocs/ClassificationTransformer.cs`, `src/Http/ApiDocs/AccessTransformer.cs`, `src/Http/ApiDocs/TenantHeaderTransformer.cs`, `src/Http/ApiDocs/ProblemResponsesTransformer.cs`, `src/Http/ApiDocs/ConditionalRequestTransformer.cs`, `src/Http/ApiDocs/ListQueryTransformer.cs`, `src/Http/ApiDocs/NormalizingTransformer.cs`, `tools/Compliance/ReferenceHost.cs`, `tests/Compliance.Tests/configuration.approved.txt`, `docs/reference/configuration-reference.md`, `tests/Http.Tests/ApiDocs/ApiDocsTests.cs`, `tests/Http.Tests/ApiDocs/ApiDocsHost.cs` | medium | 390 | `ApiDocsTests.Development_ServesA31Document`; fails: `AddApiDocs` does not exist. Also: outside Development `/openapi/v1.json` is not mapped; `ApiDocs:Enabled` maps it; `ApiDocs:OpenApiVersion=3.2` changes the version, another value fails the start; without the app's `AddOpenApi` the start fails and names the line to add. `MapYafEndpoints()` maps the document route and nothing else yet. The eight transformer classes change nothing yet and are registered in their final order, the normalizing one last. Above 400 lines: move `3.2` to a ticket of its own and say so | `dotnet test --project tests/Http.Tests -c Release` passes; V4; V2; V1 |
| T19 | feat(http): show typed ids, smart enumerations and optional members as what travels | feat | http | `08` §5; `08` §3; Q6; ADR-0048 decision 7; research §3 | T18 | `src/Http/ApiDocs/SchemaTransformer.cs`, `tests/Http.Tests/ApiDocs/SchemaTests.cs` | medium | 180 | `SchemaTests.TypedId_InABodyAndARoute_IsAUuidString`; fails: `{}` in the body and no format in the route. Also: an `Enumeration<T>` is a string with its codes as `enum`; an `Optional<T>` is the schema of `T` and not required; an unused component is not written | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T20 | feat(http): show a member's classification as x-yaf-classification | feat | http | `08` §5; `11` §2 | T18 | `src/Http/ApiDocs/ClassificationTransformer.cs`, `tests/Http.Tests/ApiDocs/ClassificationTests.cs` | medium | 120 | `ClassificationTests.PersonalMember_HasItsClassification`, for an attribute on a property, on a record's parameter and on the member's type; fails: no extension. An unclassified member has none | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T21 | feat(http): show the security schemes and the permission of each operation | feat | http | `08` §5, §2 and §7 item 2 | T18 | `src/Http/ApiDocs/AccessTransformer.cs`, `tests/Http.Tests/ApiDocs/AccessTests.cs` | medium | 220 | `AccessTests.ChangedMarker_ChangesTheDocument`: one endpoint, two request types with different permissions, two documents; fails: equal. Also each marker of "Design notes", a hand-written `RequirePermission`, the API key scheme only when API keys are on, and an endpoint mapped without any marker | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T22 | feat(http): show the tenant header on tenant-scoped operations | feat | http | `08` §5 and §3 row "Tenant" | T18 | `src/Http/ApiDocs/TenantHeaderTransformer.cs`, `tests/Http.Tests/ApiDocs/TenantHeaderTests.cs` | medium | 100 | `TenantHeaderTests.PermissionRequest_ShowsTheConfiguredHeader`, with a renamed header too; fails: no parameter. Not on an anonymous, a user-scoped or a `[CrossTenant]` operation, and none when the header source is off | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T23 | feat(application): declare the error kinds a request can answer | feat | application | `08` §5; Q4 | — | `src/Application/Errors/ProducesErrorAttribute.cs`, `src/Application/PublicAPI.Unshipped.txt`, `tests/Application.Tests/Errors/ProducesErrorAttributeTests.cs` | medium | 60 | `ProducesErrorAttributeTests.Kinds_AreReadBack`; fails: `ProducesErrorAttribute` does not exist. It takes one or more kinds, sits on the request type, and refuses none at all and an undefined value | `dotnet test --project tests/Application.Tests -c Release` passes; V2; V1 |
| T24 | feat(http): show the problem responses an operation can give | feat | http | `08` §5 and §3; Q4 | T18, T23 | `src/Http/ApiDocs/ProblemResponsesTransformer.cs`, `tests/Http.Tests/ApiDocs/ProblemResponsesTests.cs` | medium | 260 | `ProblemResponsesTests.PermissionRequestWithAValidator_Shows400401And403`; fails: only the success. The status of a kind comes from `IProblemDetailsMapper`'s table, so `422` appears when configured. Sources: the marker, a registered validator or a body, `ProducesErrorAttribute`, rate limiting, and the idempotency marker. All share one schema, with `code`, `traceId` and `errors`; the controllers' default response is replaced by them | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T25 | feat(http): show ETag, If-Match, If-None-Match and the 304 | feat | http | `08` §5, §3 row "Concurrency" and row "Idempotency"; Q5 | T18 | `src/Http/ApiDocs/ConditionalRequestTransformer.cs`, `tests/Http.Tests/ApiDocs/ConditionalRequestTests.cs` | medium | 200 | `ConditionalRequestTests.VersionedGet_ShowsETagAnd304`; fails: neither. Also: `If-Match` on an endpoint that binds `IfMatch`, required when the request is marked `[RequiresIfMatch]` or `Http:RequireIfMatch` is on, with `412`; `Idempotency-Key` on an `[Idempotent]` request with its length | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T26 | feat(http): show the query parameters of a list | feat | http | `08` §3 row "Collections" and §5 | T18 | `src/Http/ApiDocs/ListQueryTransformer.cs`, `tests/Http.Tests/ApiDocs/ListQueryTests.cs` | medium | 130 | `ListQueryTests.ListEndpoint_ShowsLimitAfterSortAndFilters`; fails: no parameter. `limit` shows the configured maximum and default, `sort` names its fields, a filter is a string. Only on an endpoint with `ListQueryAttribute` | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T27 | feat(http): write the same document on every machine and for both styles | feat | http | `08` §5 and §7 item 4; research §2, §3 | T18 | `src/Http/ApiDocs/NormalizingTransformer.cs`, `tests/Http.Tests/ApiDocs/NormalizingTests.cs` | medium | 130 | `NormalizingTests.CommentOverTwoLines_IsOneLine`; fails: the text holds a line break. Also: a JSON body or answer shows `application/json` only, a problem `application/problem+json` only, merge patch keeps its type; no `servers`; the title has no host-dependent part; tags are the route's resource in both styles | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T28 | feat(http): declare an API's versions and check them at start | feat | http | `08` §3 row "Routes", §7 item 5 | T18 | `src/Http/ApiVersions/ApiVersionsBuilder.cs`, `src/Http/ApiVersions/ApiVersionSet.cs`, `src/Http/ApiVersions/ApiVersionRoutes.cs`, `src/Http/YafHttpBuilder.cs`, `src/Http/PublicAPI.Unshipped.txt`, `src/Http.MinimalApis/YafRouteBuilderExtensions.cs`, `tests/Http.Tests/ApiVersions/ApiVersionsTests.cs` | medium | 280 | `ApiVersionsTests.RouteOfAnUndeclaredVersion_FailsTheStart`, naming the route; fails: `ApiVersionsBuilder` does not exist. `AddApiVersions(v => v.Add(1, deprecated: …, sunset: …).Add(2))`. Refused: a version below 1, one declared twice, a sunset before its deprecation. A route outside `/api/v{n}/` has no version and is not checked. The remark of `MapYafGroup` that promises a version set is replaced | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T29 | feat(http): send Deprecation and Sunset for a deprecated version | feat | http | `08` §3 row "Routes"; RFC 9745; RFC 8594; research §6 | T28 | `src/Http/ApiVersions/DeprecationHeadersMiddleware.cs`, `src/Http/YafHttpExtensions.cs`, `tests/Http.Tests/ApiVersions/DeprecationHeadersTests.cs` | medium | 130 | `DeprecationHeadersTests.DeprecatedVersion_SendsBothHeaders`: `Deprecation: @<unix time>` and `Sunset` as an HTTP date; fails: neither. Also on a refusal such as `401`, and not on the other version or on an endpoint without one | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T30 | feat(http): write one OpenAPI document per version | feat | http | `08` §3 row "Routes", §5, §7 item 5 | T28 | `src/Http/ApiDocs/ApiDocsSetup.cs`, `src/Http/ApiDocs/DeprecationTransformer.cs`, `tests/Http.Tests/ApiDocs/VersionedDocumentsTests.cs` | medium | 150 | `VersionedDocumentsTests.TwoVersions_GiveTwoDocuments`, each with its own operations only; fails: both in each. An operation of a deprecated version has `deprecated: true` and its sunset in the description. A declared version without its `AddOpenApi` fails the start, naming the line. An endpoint without a version is in every document | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T31 | feat(http): generate the document without starting the service's background work | feat | http | `08` §5; Q2; research §2 | T30 | `src/Http/ApiDocs/DocumentGeneration.cs`, `src/Http/ApiDocs/ApiDocsSetup.cs`, `tests/Http.Tests/ApiDocs/DocumentGenerationTests.cs` | medium | 170 | `DocumentGenerationTests.DuringGeneration_NoHostedServiceOrStartupCheckIsRegistered`: a builder set up as if the entry assembly were the tool's, with a hosted service and a check that throw, starts and gives its document; fails: it throws. The web host's own service stays. Outside generation the services are untouched. The XML docs of `AddApiDocs` say what happens and which project properties to set, with `--openapi-version` | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T32 | test(http): compare the documents of the two styles | test | http | `08` §7 item 4 | T19, T20, T21, T22, T24, T25, T26, T27 | `tests/Fixtures/ParityApp.MinimalApis/MinimalApisHost.cs`, `tests/Fixtures/ParityApp.MinimalApis/ParityApp.MinimalApis.csproj`, `tests/Fixtures/ParityApp.MinimalApis/Endpoints/PatchItemEndpoint.cs`, `tests/Fixtures/ParityApp.MinimalApis/Endpoints/ReplaceItemEndpoint.cs`, `tests/Fixtures/ParityApp.Controllers/ControllersHost.cs`, `tests/Fixtures/ParityApp.Controllers/ParityApp.Controllers.csproj`, `tests/Http.Parity.Tests/OpenApiDocumentTests.cs`, `tests/Http.Parity.Tests/openapi-controllers.approved.json`, `tests/Http.Parity.Tests/openapi-minimal-apis.approved.json` | low | 260 | `OpenApiDocumentTests.BothStyles_HaveEquivalentOperationsAndIdenticalSchemas`: same paths, methods, parameters, statuses and media types, and equal schemas; then one approved file per style. Shown failing by a local break that drops a parameter in one style. Both hosts call `AddApiDocs`. The body records of `PATCH` and `PUT` get one name in both hosts. A real difference between the styles is a defect: stop with `needs-human`, do not exempt it in the comparison | `dotnet test --project tests/Http.Parity.Tests -c Release` (Docker) passes; V2; V1 |
| T33 | feat(http): let a documentation page have its own content security policy | feat | http | `08` §5, §6; Q1; research §4 | T28 | `src/Http/ApiDocs/ApiDocsPagePolicy.cs`, `src/Http/Headers/SecurityHeadersMiddleware.cs`, `src/Http/PublicAPI.Unshipped.txt`, `tests/Http.Tests/Headers/ApiDocsPagePolicyTests.cs` | medium | 150 | `ApiDocsPagePolicyTests.Development_ThePageSendsItsOwnPolicy`; fails: `default-src 'none'`. Outside Development the page sends `ApiDocs:ContentSecurityPolicy`, and the strict default when that is unset. Every other endpoint keeps the strict policy in every environment, and no other header changes | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T34 | feat(http): add package YAF.Http.Scalar with the documentation UI | feat | http | `08` §5; Q1, Q13; ADR-0014 decision 7; research §4 | T14, T33 | `YAF.slnx`, `src/Http.Scalar/Http.Scalar.csproj`, `src/Http.Scalar/YafScalarExtensions.cs`, `src/Http.Scalar/PublicAPI.Shipped.txt`, `src/Http.Scalar/PublicAPI.Unshipped.txt`, `tests/Http.Scalar.Tests/Http.Scalar.Tests.csproj`, `tests/Http.Scalar.Tests/ScalarPageTests.cs`, `tests/Architecture.Tests/DependencyTests.cs` | high | 280 | `ScalarPageTests.Development_ServesThePageWithANonce`; fails: the package does not exist. `MapYafScalar()` maps nothing when the docs are off. Telemetry, the developer toolbar, the assistant, MCP and a proxy are off; nothing is loaded from another origin; the script's nonce equals the header's. `DependencyTests` gets the package's row: `YAF.Http` and Scalar only | `dotnet test --project tests/Http.Scalar.Tests -c Release` and `dotnet test --project tests/Architecture.Tests -c Release` pass; V2; V1 |
| T35 | feat(http): refuse an unsafe start of the documentation UI | feat | http | `08` §5, §7 item 6; hard rule 2 | T34 | `src/Http.Scalar/ScalarStartupCheck.cs`, `src/Http.Scalar/YafScalarExtensions.cs`, `tests/Http.Scalar.Tests/ScalarStartupTests.cs` | medium | 180 | `ScalarStartupTests.EnabledOutsideDevelopmentWithoutAPolicy_FailsTheStart`, naming `ApiDocs:ContentSecurityPolicy`; fails: it starts. `PrefilledSecret_FailsTheStart`, one case per member of research §4 and per OAuth flow secret, in every environment; the message names the member, never the value | `dotnet test --project tests/Http.Scalar.Tests -c Release` passes; V2; V1 |
| T36 | feat(http): add the endpoints for errors and capabilities | feat | http | `08` §4 | T33 | `src/Http/Endpoints/CatalogEndpoints.cs`, `src/Http/YafEndpointExtensions.cs`, `src/Http/HttpOptions.cs`, `src/Http/PublicAPI.Unshipped.txt`, `tests/Compliance.Tests/configuration.approved.txt`, `docs/reference/configuration-reference.md`, `tests/Http.Tests/Endpoints/CatalogEndpointsTests.cs` | medium | 240 | `CatalogEndpointsTests.Errors_ListsCodeKindAndTemplate`; fails: `404` or `401`. Both need a signed-in caller and no tenant. `Http:AnonymousCapabilities` opens `/capabilities`. Both answers are sorted, so they are stable, and name no .NET type. Neither is in a document | `dotnet test --project tests/Http.Tests -c Release` passes; V4; V2; V1 |
| T37 | feat(application): offer the configuration fingerprint through a port | feat | infrastructure | `09` §9; `10` §3 | T23 | `src/Application/Configuration/IConfigurationFingerprint.cs`, `src/Application/PublicAPI.Unshipped.txt`, `src/Infrastructure/Configuration/StartupDiagnostics.cs`, `src/Infrastructure/YafInfrastructureServiceCollectionExtensions.cs`, `tests/Infrastructure.Tests/Configuration/StartupDiagnosticsTests.cs` | medium | 130 | `StartupDiagnosticsTests.Fingerprint_OfThePort_IsTheLoggedOne`; fails: `IConfigurationFingerprint` does not exist. It is the same value also when logging at Information is off, where nothing computes it today | `dotnet test --project tests/Infrastructure.Tests -c Release` passes; V2; V1 |
| T38 | feat(application): add the built-in permission yaf.operate | feat | application | Q8; `09` §4 | — | `src/Application/Authorization/CapabilityProvider.cs`, `tests/Application.Tests/Authorization/CapabilityTests.cs` | high | 40 | `CapabilityTests.BuiltIn_HasOperateAsPrivileged`; fails: not found. A privileged permission is not served from the cache. No role gets it by itself | `dotnet test --project tests/Application.Tests -c Release` passes; V2; V1 |
| T39 | feat(http): add /.well-known/yaf | feat | http | `08` §4; `09` §9; Q8 | T30, T36, T37, T38 | `src/Http/Endpoints/WellKnownEndpoint.cs`, `src/Http/YafEndpointExtensions.cs`, `tests/Http.Tests/Endpoints/WellKnownEndpointTests.cs` | medium | 180 | `WellKnownEndpointTests.Anonymous_SeesServiceVersionsAndNoFingerprint`; fails: `401`. Links to the documents only when they are served. A caller with `yaf.operate` in the request's tenant also sees the fingerprint; a signed-in one without it does not. It names no YAF version and no package to an anonymous caller | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T40 | feat(application): add the contract of notifications | feat | application | `04` §9; `08` §4; Q7 | T37 | `src/Application/Notifications/INotificationBroadcaster.cs`, `src/Application/Notifications/Notification.cs`, `src/Application/PublicAPI.Unshipped.txt`, `tests/Application.Tests/Notifications/NotificationTests.cs` | medium | 130 | `NotificationTests.BlankType_Throws`; fails: `Notification` does not exist. A tenant, an optional user, a type in the form of a wire name and named ids. The port publishes, and subscribes for a tenant and a user. The XML docs say: best effort, this instance only, no personal data, read the resource | `dotnet test --project tests/Application.Tests -c Release` passes; V2; V1 |
| T41 | feat(infrastructure): fan notifications out in memory | feat | infrastructure | `08` §4; Q7 | T40 | `src/Infrastructure/Notifications/InMemoryNotificationBroadcaster.cs`, `src/Infrastructure/YafInfrastructureServiceCollectionExtensions.cs`, `tests/Infrastructure.Tests/Notifications/InMemoryNotificationBroadcasterTests.cs` | medium | 220 | `InMemoryNotificationBroadcasterTests.AnotherTenantsNotification_IsNotReceived`; fails: no implementation. Also: one for a user reaches that user only; a slow subscriber loses the oldest and never blocks the publisher; a cancelled subscription leaves nothing behind. An app's own registration wins | `dotnet test --project tests/Infrastructure.Tests -c Release` passes; V2; V1 |
| T42 | feat(http): stream notifications as server-sent events | feat | http | `08` §4, §6; Q7 | T39, T40 | `src/Http/Endpoints/NotificationsEndpoint.cs`, `src/Http/YafEndpointExtensions.cs`, `tests/Http.Tests/Endpoints/NotificationsEndpointTests.cs` | medium | 230 | `NotificationsEndpointTests.Member_ReceivesTheTenantsNotification`, over a broadcaster of the test; fails: `404` or `401`. A caller who is no member of the tenant is refused. The 30-second request timeout does not apply. The stream ends when the client leaves and when the host stops. Before writing it, check that `TypedResults.ServerSentEvents` flushes each event; note the version on the ticket | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T43 | feat(application)!: list the parked messages of the outbox | feat | persistence | `06` §3.1; Q9 | T40 | `src/Application/Messaging/IOutboxAdmin.cs`, `src/Application/Messaging/ParkedMessage.cs`, `src/Application/PublicAPI.Unshipped.txt`, `src/Persistence.EfCore/Messaging/EfOutboxAdmin.cs`, `tests/Persistence.EfCore.PostgreSql.Tests/Messaging/OutboxAdminTests.cs` | high | 180 | `OutboxAdminTests.ListParked_ShowsTheTenantsParkedRowsOnly`; fails: `ParkedMessage` does not exist. Oldest first, at most the limit; not released, discarded or published ones. It holds no payload and no failure text | `dotnet test --project tests/Persistence.EfCore.PostgreSql.Tests -c Release --filter-query "/*/*/OutboxAdminTests/*"` (Docker) passes; V2; V1 |
| T44 | feat(http): add the admin endpoints of the outbox | feat | http | `06` §3.1; Q8, Q9; `09` §7 | T36, T38, T43 | `src/Http/Endpoints/OutboxAdminEndpoints.cs`, `src/Http/YafAdminEndpointExtensions.cs`, `src/Http/PublicAPI.Unshipped.txt`, `tests/Http.Tests/Endpoints/OutboxAdminEndpointsTests.cs` | medium | 260 | `OutboxAdminEndpointsTests.WithoutThePermission_Is403`; fails: `401`, as nothing is mapped. `GET /admin/outbox/parked`, `POST /admin/outbox/{messageId}/release` and `/discard` with a reason. A blank reason or one with a control character is `400`, checked with the input guard's own reader. The endpoints dispatch no request, so each carries `RequirePermission("yaf", "operate")`. Without an outbox the call maps none of them | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T45 | feat(http): add the admin endpoints of the jobs | feat | http | `07` §1.1; Q8; `09` §7 | T44 | `src/Http/Endpoints/JobAdminEndpoints.cs`, `src/Http/YafAdminEndpointExtensions.cs`, `tests/Http.Tests/Endpoints/JobAdminEndpointsTests.cs` | medium | 230 | `JobAdminEndpointsTests.List_FiltersByStatus`; fails: `401`, as nothing is mapped. `GET /admin/jobs`, `POST /admin/jobs/{jobId}/requeue` and `/cancel` with a reason, checked as in T44. The limit is clamped. The answer leaves out the last error's text: it may quote data; it says only that there is one | `dotnet test --project tests/Http.Tests -c Release` passes; V2; V1 |
| T46 | feat(sample): commit Catalog's OpenAPI document and map the framework endpoints | feat | sample | `08` §1, §4, §5; Q1–Q3, Q12; `16` §2; research §2 | T13, T31, T32, T35, T42, T17 | `samples/conference/src/Services/Catalog/Api/Catalog.Api.csproj`, `samples/conference/src/Services/Catalog/Api/Program.cs`, `samples/conference/src/Services/Catalog/Api/Sessions/`, `samples/conference/src/Services/Catalog/Api/openapi/v1.json`, `samples/conference/src/Services/Catalog/Application/Catalog.Application.csproj`, `samples/conference/src/Services/Catalog/Application/Sessions/`, `samples/conference/tests/Catalog/Api.IntegrationTests/Security/authorization.approved.txt`, `samples/conference/README.md` | low | 200 | Check first: `test -f samples/conference/src/Services/Catalog/Api/openapi/v1.json` fails. The build writes it. Handlers become `internal`; requests get `ProducesErrorAttribute` where a handler answers more than its marker and validator show; the health endpoints get no rate limit. The inventory's new lines are the framework endpoints with the access of `08` §4, and nothing else. The README says how to rebuild the document. Before it is ready, one clean build on Linux (the CI run, or a container) gives the same file; note the result in the pull request | `dotnet build samples/conference/src/Services/Catalog/Api -c Release --no-incremental` and then `git diff --exit-code -- samples/conference/src/Services/Catalog/Api/openapi` exit 0; V5; V2; V1 |
| T47 | feat(sample): commit Registrations' OpenAPI document and map the framework endpoints | feat | sample | as T46 | T13, T31, T32, T35, T42, T17 | `samples/conference/src/Services/Registrations/Api/Registrations.Api.csproj`, `samples/conference/src/Services/Registrations/Api/Program.cs`, `samples/conference/src/Services/Registrations/Api/Attendees/`, `samples/conference/src/Services/Registrations/Api/Registrations/`, `samples/conference/src/Services/Registrations/Api/Sessions/`, `samples/conference/src/Services/Registrations/Api/openapi/v1.json`, `samples/conference/src/Services/Registrations/Application/`, `samples/conference/tests/Registrations/Api.IntegrationTests/Security/authorization.approved.txt` | low | 200 | Check first: `test -f samples/conference/src/Services/Registrations/Api/openapi/v1.json` fails. As T46, without the README. In the Application project only the project file and the attributes on requests change | `dotnet build samples/conference/src/Services/Registrations/Api -c Release --no-incremental` and then `git diff --exit-code -- samples/conference/src/Services/Registrations/Api/openapi` exit 0; V5; V2; V1 |
| T48 | ci: fail when a committed OpenAPI document differs from the build | ci | ci | `08` §5; `17` §2; Q2 | T46, T47 | `.github/workflows/ci.yml` | high | 15 | After the build step of `build-test`: `git status --porcelain -- 'samples/**/openapi/'` must print nothing, and a difference is shown. Shown failing by running the step's script locally with one changed comment. The owner reads the diff and pushes the branch | the step passes in the pull request's own run; the local break makes it exit 1; V1 |
| T49 | test(http): run two versions side by side in both styles | test | http | `08` §7 item 5 | T29, T30 | `tests/Http.MinimalApis.Tests/Routes/ApiVersionTests.cs`, `tests/Http.Controllers.Tests/ApiVersionTests.cs` | low | 180 | In each style, `ApiVersionTests.TwoVersions_AnswerAndAreDocumentedApart`: `/api/v1/` deprecated and `/api/v2/` on one resource, different answers, two documents, and the headers on the first only. Shown failing by a local break that leaves out one version's headers. It needs no versioning library: `E7` of the exit check holds that | `dotnet test --project tests/Http.MinimalApis.Tests -c Release` and `dotnet test --project tests/Http.Controllers.Tests -c Release` pass; V2; V1 |
