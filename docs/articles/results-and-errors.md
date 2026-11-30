# Results and errors

YAF code reports a business outcome as a value, not an exception. A use case that can fail returns a <xref:YAF.Core.Results.Result> or a <xref:YAF.Core.Results.Result%601>: a success, or a failure with one or more errors. Each error comes from a descriptor declared once, in an error catalogue, with a stable code that clients match on. An exception means a bug or an infrastructure failure, and it propagates to the edge of the application, where it is handled once.

The types live in `YAF.Core`, in the namespace `YAF.Core.Results`. YAF uses no third-party result or union library.

## Results

`Result` is a success or a list of errors. `Result<T>` is a success with a value of type `T`, or a list of errors. Both are read-only structs and implement <xref:YAF.Core.Results.IResult> (`IsSuccess`, `Errors`), so pipeline code can inspect any result without knowing `T`.

- `IsSuccess` and `IsFailure` tell the two apart.
- `Value` returns the value of a success and throws `InvalidOperationException` on a failure.
- `Errors` lists the errors in order; on a success it is empty. `FirstError` returns the first one and throws on a success.
- `Result.Success()`, `Result.Success(value)`, `Result.Failure(error)` and `Result.Failure(errors)` create results. A failure needs at least one error.

A method that returns `Result<T>` can return a value, an `Error`, an `ErrorDescriptor`, an `Error[]` or a `List<Error>`, and the result is converted implicitly. There is no conversion back to `T`: read `Value` after checking `IsSuccess`, or use the combinators below.

C# allows no user-defined conversion from an interface type. For a `T` that is an interface, such as `IReadOnlyList<string>`, return `Result.Success(value)`, which works for every `T`:

[!code-csharp[](../../tests/Core.Tests/Results/ResultTests.cs#interface-value)]

The union conversions that `Result<T>` gets from `[Union]` (see [Exhaustive switch](#exhaustive-switch)) also convert from an interface `T` and from `IReadOnlyList<Error>`. For a `Result<IReadOnlyList<Error>>` that conversion is ambiguous, so it has none from that list; use `Result.Success(value)` there.

To pass a failure on to a result of another type, convert its errors to an array:

[!code-csharp[](../../tests/Core.Tests/Results/ResultTests.cs#propagate-errors)]

### Default results

`default(Result)` and `default(Result<T>)` are failures with the error <xref:YAF.Core.Results.CoreErrors.Uninitialised> (code `core.uninitialised`, kind `Failure`). An uninitialised field or array element is never a silent success:

[!code-csharp[](../../tests/Core.Tests/Results/ResultTests.cs#default-result)]

### Failures of an unknown result type

Generic code that knows its result type only as a type parameter, such as a pipeline middleware that stops a request before its handler runs, cannot use the implicit conversions. <xref:YAF.Core.Results.ResultFactory>`.Failure<TResult>(errors)` creates a failure of `TResult`, which is `Result` or a `Result<T>`, with the errors in the given order. The errors come from descriptors of a catalogue, as everywhere else, for example `[Errors.NotAllowed.ToError()]`. The factory uses no reflection and no generated code. It throws `ArgumentException` when the list is empty or holds `null`, and `InvalidOperationException`, naming the type, for any other `IResult`.

## Errors and descriptors

An <xref:YAF.Core.Results.ErrorDescriptor> declares an error: its code, its <xref:YAF.Core.Results.ErrorKind> and its English message template. An <xref:YAF.Core.Results.Error> is one occurrence of it, carried by a failed result, with the filled message, an optional `Target` and the template `Arguments`.

The kind is part of the declaration and decides the HTTP status at the edge, so one error always gives one status:

| Kind | For | Status |
|---|---|---|
| `Validation` | The input or the requested change breaks a rule | 400 (422 when configured) |
| `Unauthenticated` | No valid identity | 401 |
| `Forbidden` | The identity lacks the permission | 403 |
| `NotFound` | Does not exist, or is not visible to the caller | 404 |
| `Conflict` | A state conflict: duplicate, stale version | 409 |
| `PreconditionFailed` | The expected version the client sent does not match | 412 |
| `RateLimited` | Too many requests | 429 |
| `Unavailable` | A dependency is down; a retry is safe | 503 |
| `Failure` | Anything else | 500 |

A descriptor creates its errors three ways:

- `ToError()` uses the template as the message, with no target and no arguments. Returning the descriptor itself does the same.
- `With((name, value), …)` fills the `{Name}` placeholders and keeps the arguments, for client-side localisation. Placeholder names are case-sensitive; values are formatted with the invariant culture; a placeholder without an argument stays as it is.
- `At(target)` sets the property path the error is about, for example `speakers[1].email`. Validation errors carry one.

[!code-csharp[](../../tests/Core.Tests/Results/ErrorDescriptorTests.cs#fill-arguments)]

[!code-csharp[](../../tests/Core.Tests/Results/ErrorDescriptorTests.cs#target)]

The message is safe to show to an end user. Values the user sent appear only through template arguments, never concatenated into the template.

## Error catalogues

Every error is a `static readonly ErrorDescriptor` field of a class that implements the marker interface <xref:YAF.Core.Results.IErrorCatalog>. By convention the class is nested in the type that returns the errors and is named `Errors`, in aggregates, handlers and validators alike, with one catalogue per declaring type. Each field is initialised by the factory of its kind on <xref:YAF.Core.Results.Error>: `Error.Validation`, `Error.Unauthenticated`, `Error.Forbidden`, `Error.NotFound`, `Error.Conflict`, `Error.PreconditionFailed`, `Error.RateLimited`, `Error.Unavailable` or `Error.Failure`. A factory takes only the message template:

[!code-csharp[](../../tests/Core.Tests/Results/ErrorFactoryTests.cs#catalogue)]

A method then returns the field, or an error created from it with `With` or `At`.

## Generated error codes

The factories take no code. At compile time the error code generator, shipped inside the `YAF.Core` package, replaces each factory call in a catalogue with a descriptor that carries the generated code.

The default code is `<service code>.<declaring type path>.<field>`, in snake case and joined by dots:

- the service code is the MSBuild property `YafServiceCode` of the project that declares the error, for example `catalog`;
- the declaring type path is the chain of types that contain the catalogue, outermost first, without the namespace, without type parameters and without the catalogue class itself;
- each name is converted to snake case: `NoFreeSeats` gives `no_free_seats`, `HTTPRequest` gives `http_request`.

So the field `Full` of `Session.Errors`, in a project with `YafServiceCode` `catalog`, has the code `catalog.session.full`.

Renaming the field or its declaring type changes the default code. For a code that clients depend on, pin it with <xref:YAF.Core.Results.ErrorCodeAttribute> on the field, for example `[ErrorCode("catalog.session.title_required")]`. The attribute replaces the whole code, service code included.

A code is lower-case `[a-z0-9_.]`, does not start or end with a dot, and has at most 100 characters. A changed or removed code is a breaking change.

## The catalogue of a service

A service declares its errors in several assemblies: domain, application, infrastructure. Its error catalogue is all of them together, with YAF's own errors, because a client can receive those too. YAF's codes start with `core.`, for example `core.uninitialised` and `core.concurrency.conflict`.

In each project that sets `YafServiceCode` and declares at least one catalogue field, the generator also emits an error registry, an <xref:YAF.Core.Results.IErrorRegistry> that lists every catalogue field in declaration order, and the assembly attribute <xref:YAF.Core.Results.YafServiceAttribute> that names it. The catalogue is read from these registries; no types are scanned. A project without `YafServiceCode` gets no registry, even when each of its descriptors has a code of its own. A private catalogue, or one nested in a generic type, is left out of the registry.

<xref:YAF.Application.Errors.IErrorCatalogProvider>, in `YAF.Application` and registered by `AddYafApplication`, lists the errors of every loaded assembly that carries the attribute and of the assemblies added with `AddHandlersFrom<TMarker>()`. Each <xref:YAF.Application.Errors.ErrorCatalogEntry> holds the descriptor and the full name of the type that declares it. The provider reads the catalogue once, when it is first resolved; an assembly loaded later is not listed.

Codes are unique per service, across its assemblies. `YAF3002` sees one compilation only, and the default code leaves out the namespace: a field `NotFound` of `Session.Errors` in the domain and one of the catalogue of another `Session` type in the application layer get the same code. When the host starts, a check that `AddYafApplication` registers throws an `InvalidOperationException` that names each shared code and the types that declare it, and the host does not start. The approval test (see [Testing it](#testing-it)) fails the same way. The fix is an `[ErrorCode]` on one of the two fields.

## Combinators

A small set of combinators chains results. Each skips its function on a failure and passes the errors on unchanged, a `default` result included:

| Member | Does |
|---|---|
| `Match(onSuccess, onFailure)` | Returns the value of one of the two functions |
| `Switch(onSuccess, onFailure)` | Runs one of the two actions |
| `Map(selector)` | Turns the value into another value |
| `Then(continuation)` | Continues with another operation that returns a result |
| `Ensure(predicate, descriptor)` | Fails with the descriptor's error when the predicate is false |
| `Tap(action)` | Runs an action with the value and keeps the result |
| `Else(fallback)` | Turns a failure into a success with a value computed from the errors |

The non-generic `Result` has `Then(action)`, `Then(() => Result)` and `Then(() => Result<T>)`, to continue from a result without a value. `Result.Combine(results)` succeeds when all of them succeed and otherwise returns all their errors, in order.

[!code-csharp[](../../tests/Core.Tests/Results/ResultCombinatorTests.cs#then)]

[!code-csharp[](../../tests/Core.Tests/Results/ResultCombinatorTests.cs#ensure)]

[!code-csharp[](../../tests/Core.Tests/Results/ResultCombinatorTests.cs#combine)]

Each combinator has an asynchronous form with a `Task` overload and a `ValueTask` overload: `MatchAsync`, `SwitchAsync`, `MapAsync`, `ThenAsync`, `EnsureAsync`, `TapAsync` and `ElseAsync`. The overload follows the delegate: a delegate returning a `ValueTask` gives a `ValueTask`.

[!code-csharp[](../../tests/Core.Tests/Results/ResultAsyncTests.cs#then-async)]

Stop chaining when an `if (result.IsFailure) return …` reads better.

## Exhaustive switch

`Result<T>` carries the C# `[Union]` attribute through its public nested interface <xref:YAF.Core.Results.Result%601.IUnionMembers>, so a `switch` over a result is a union of the value and the error list. The compiler checks that both cases are handled, and the success path allocates nothing. A `default` result takes the error case:

[!code-csharp[](../../tests/Core.Tests/Results/ResultUnionTests.cs#exhaustive-switch)]

The non-generic `Result` carries no `[Union]`: its only case would be the error list.

## Diagnostics

The analyzers shipped in `YAF.Core` keep catalogues correct at compile time. The full list, with how to fix each diagnostic, is in the analyzers article.

| Id | Severity | Reports |
|---|---|---|
| `YAF3001` | Error | An `Error` or `ErrorDescriptor` created outside the initialiser of a static field of an `IErrorCatalog` |
| `YAF3002` | Error | Two descriptors with the same code in one compilation |
| `YAF3003` | Warning | A message placeholder without a matching argument at a `With` call |
| `YAF3004` | Error | A factory call that needs a default code while `YafServiceCode` is missing or invalid, or a code that breaks the rules above |

## Rules

1. Domain factories and fallible behaviours, value object `Create`, validators and handlers return `Result` or `Result<T>`.
2. Every error is a `static readonly ErrorDescriptor` field of a nested class named `Errors` implementing `IErrorCatalog`. Never create an `Error` inline (`YAF3001`).
3. The kind is chosen at the declaration, never at the return site.
4. Codes are unique in a compilation (`YAF3002`) and across the assemblies of a service (the startup check and the approval test). Pin a code that clients depend on with `[ErrorCode]`. A changed or removed code is a breaking change.
5. Messages are English, safe to show to an end user, with no secrets or internals. User values appear only through placeholders filled by `With` (`YAF3003`).
6. A result never carries an exception. Do not catch an unexpected exception to turn it into a result; let it propagate.
7. A resource of another tenant, or one the caller may not see, is reported as `NotFound`.
8. Validation errors carry a `Target`.
9. `default(Result<T>)` is a failure. Create a success with a value or `Result.Success(value)`.
10. Each service has an approval test of its whole catalogue. Change `errors.approved.txt` only on purpose, after reading each changed line.

## Configuration

Set the MSBuild property `YafServiceCode` in every project that declares errors with the factories, for example `<YafServiceCode>catalog</YafServiceCode>`. It is the first segment of each default code and must be one segment of `[a-z0-9_]`. The project references `YAF.Core` directly, so that the generator runs in it.

Without the generator the factories throw `InvalidOperationException`, with a message that names the package and the property; called from a static field initialiser, the catalogue fails at type initialisation. There is no fallback code:

[!code-csharp[](../../tests/Core.Tests/Results/ErrorFactoryTests.cs#missing-generator)]

Nothing else in this building block is configured. The HTTP status of `Validation` errors is an option of the HTTP adapters.

## Testing it

- Assert on error codes, never on messages: compare `result.FirstError.Code` with `Errors.X.Code` of the catalogue.
- Test the failure paths too, not only the success, and a `default` result where a result can be left uninitialised.
- A test name says the method, the scenario and the expected outcome, for example `Ensure_OnSuccessAndPredicateFalse_FailsWithDescriptor`.

### The approval test of the catalogue

Clients match on codes, so each service has one test that compares its whole catalogue with the committed file `errors.approved.txt`, and a change shows up in review. <xref:YAF.Testing.ErrorCatalogAssert>`.MatchesApproved(assemblies)`, in `YAF.Testing`, makes that comparison. Pass every assembly whose errors a client of the service can receive: each of the service's own that declares errors, and those of the YAF packages it uses. An assembly without a `YafService` attribute adds nothing, and one given twice is read once.

The file lies in the directory of the test's source file; the optional `name` replaces `errors` in its name. It holds one line `<code> | <Kind> | <template>` per error, ordered by code, for example `catalog.session.full | Conflict | Session has no free seats (capacity {Capacity}).`

- When two errors share a code, the assertion fails naming the code and the type and field of each declaration, and compares no file.
- Otherwise it compares as `Approvals.Verify` does: when the catalogue differs, or the file is missing, it writes `errors.received.txt` beside it and fails listing the added lines with `+` and the removed lines with `-`.
- Read each line. An added error is a new line. A changed or removed code is a breaking change and needs a breaking-change commit. When the difference is intended, replace the approved file with the received file and commit it with the change.
- The test project sets `DeterministicSourcePaths` to `false`, as for every approval file (see the testing article).

The snippets in this article are tests of `YAF.Core` that show these points. Those tests run without the generator, so they declare their descriptors with `new ErrorDescriptor(code, kind, template)`. An application's tests use the catalogue of the code under test.
