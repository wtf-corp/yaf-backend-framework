# Analyzers

`YAF.Core` ships Roslyn analyzers next to its source generators. They run in every project that references `YAF.Core` and report, at compile time, code that the building blocks of YAF cannot accept: a raw `Guid` where a typed id belongs; an error that is not declared once, in a catalogue, with a valid and unique code; a memento data class the generator cannot complete; an aggregate version set outside persistence; a classified member that is stored in clear when it may not be, or that the generated code cannot encrypt; a memento with personal data that names no data subject; a protected column read so that it returns ciphertext; a request or handler that the dispatcher cannot run as declared; a permission that no capability catalogue declares; an execution context created outside YAF; a message transport used outside infrastructure and adapters; an endpoint that takes a data access or domain type, whose request cannot be determined, or that maps a system-only request; configuration injected where typed options belong; and a type logged with `[LogProperties]` whose properties are not classified.

Each diagnostic has the id `YAF`, the number of the specification file of its area and a three-digit sequence: `YAF2009` belongs to the domain, `YAF3001` to results and errors. A diagnostic of severity Error fails the build. A Warning fails it too where warnings are treated as errors, as in YAF itself.

A diagnostic marks code to change. Fix the code as described below; do not silence the diagnostic. The exceptions are a deliberate call that `YAF2011` reports and a test that must create an execution context, as their sections say.

| Id | Category | Severity | Title |
|---|---|---|---|
| [`YAF2008`](#yaf2008) | `YAF.Mementos` | Error | Member cannot be stored in clear |
| [`YAF2009`](#yaf2009) | `YAF.Ids` | Warning | Raw Guid id parameter |
| [`YAF2010`](#yaf2010) | `YAF.Mementos` | Error | Invalid memento data class |
| [`YAF2011`](#yaf2011) | `YAF.Domain` | Warning | Aggregate version set outside persistence |
| [`YAF2012`](#yaf2012) | `YAF.Mementos` | Error | Memento names no data subject |
| [`YAF3001`](#yaf3001) | `YAF.Errors` | Error | Error created outside an error catalogue |
| [`YAF3002`](#yaf3002) | `YAF.Errors` | Error | Two errors have the same code |
| [`YAF3003`](#yaf3003) | `YAF.Errors` | Warning | Message placeholder without an argument |
| [`YAF3004`](#yaf3004) | `YAF.Errors` | Error | Error code cannot be computed or is invalid |
| [`YAF3005`](#yaf3005) | `YAF.Errors` | Error | Error registry cannot list a catalogue field |
| [`YAF4001`](#yaf4001) | `YAF.Application` | Error | Request result type is not a result |
| [`YAF4002`](#yaf4002) | `YAF.Application` | Warning | Dispatcher used inside a handler |
| [`YAF4003`](#yaf4003) | `YAF.Application` | Error | Permission declared in no capability catalogue |
| [`YAF4004`](#yaf4004) | `YAF.Application` | Error | Execution context created outside YAF |
| [`YAF4005`](#yaf4005) | `YAF.Application` | Error | Two handlers for one request |
| [`YAF5001`](#yaf5001) | `YAF.Mementos` | Error | Protected column read without the unprotecting helper |
| [`YAF5002`](#yaf5002) | `YAF.Mementos` | Error | Protected member has a type that cannot be protected |
| [`YAF6001`](#yaf6001) | `YAF.Messaging` | Error | Message transport used outside infrastructure and adapters |
| [`YAF8001`](#yaf8001) | `YAF.Http` | Warning | Data access or domain type injected into an endpoint |
| [`YAF8002`](#yaf8002) | `YAF.Http` | Error | Controller action's request cannot be determined |
| [`YAF8003`](#yaf8003) | `YAF.Http` | Error | System-only request mapped to an endpoint |
| [`YAF10001`](#yaf10001) | `YAF.Configuration` | Error | IConfiguration injected outside a composition root |
| [`YAF12001`](#yaf12001) | `YAF.Observability` | Error | LogProperties on an unclassified type |

## YAF2008

**Member cannot be stored in clear.** Error. Message: "'{0}' cannot be stored in clear: {1}", where the second part says what is wrong:

- "it is secret data";
- "it is sensitive personal data";
- "it has no reason".

**What it reports.** A property or field marked <xref:YAF.Core.Classification.StoredInClearAttribute> that is classified <xref:YAF.Core.Classification.SecretDataAttribute> or <xref:YAF.Core.Classification.SensitivePersonalDataAttribute>, or whose reason is empty or white space. The classifications of the member and of its type add up; a nullable value type is classified by its underlying type. `[StoredInClear]` keeps a <xref:YAF.Core.Classification.PersonalDataAttribute> member unencrypted so that the store can sort or search it, and its reason is listed in the data inventory. Sensitive personal data and secrets are always encrypted. The diagnostic is reported at the attribute. Generated code is not reported.

**Example.** A memento member `string Surname` classified `[PersonalData]` and marked `[StoredInClear("attendee list is sorted by surname")]` is not reported. The same member marked `[StoredInClear("")]` is reported, and so is a member classified `[SensitivePersonalData]` with any reason.

**How to fix it.** Give a `[PersonalData]` member the reason the store needs its value in clear. Remove the attribute from a secret or sensitive member: it is encrypted.

## YAF2009

**Raw Guid id parameter.** Warning. Message: "The parameter '{0}' of '{1}' is a raw Guid; use a typed id".

**What it reports.** A parameter of type `Guid` or `Guid?` whose name is `id` or ends with `Id`, on a method, constructor or indexer that is public or protected, in a type that is visible outside its assembly. In a job, a type that implements <xref:YAF.Application.Jobs.IJob> itself or through a base type, such a parameter of any member is reported whatever the accessibility of the job or the member; a type nested in a job keeps the rule above. A raw `Guid` lets the id of one aggregate be passed where another's is expected. Generated code and the static `From(Guid)` of a type that implements <xref:YAF.Core.Ids.ITypedId%601> for itself are not reported. Neither is a member of an integration event contract that is no job, a type that implements <xref:YAF.Core.Messaging.IIntegrationEvent> itself or through a base type, or of a type nested in one: a contract carries plain ids, and its consumer turns each into its own domain's typed id before anything reaches the domain.

**Example.** A public method `Register(Guid sessionId)` is reported. `Register(SessionId sessionId)`, where `SessionId` is a typed id, is not. A contract `public sealed record SessionPublishedV1(Guid SessionId, string Title) : IIntegrationEvent` is not reported either; the same record without the interface is. An `internal sealed record SessionReminder(Guid SessionId) : IJob` is reported; `SessionReminder(SessionId SessionId)` is not. A record that is both a job and a contract is reported: make them two types.

**How to fix it.** Declare a typed id for the aggregate with <xref:YAF.Core.Ids.TypedIdAttribute> and use it as the parameter type. Each aggregate type has its own id type; do not reuse one across aggregates.

## YAF2010

**Invalid memento data class.** Error. Message: "The memento data class '{0}' {1}", where the second part says what is wrong:

- "is not partial";
- "implements no memento interface";
- "implements more than one memento interface: '…'";
- "needs a [MementoData] class for the child memento interface '…'".

**What it reports.** A class marked with <xref:YAF.Persistence.EfCore.MementoDataAttribute> whose members the generator cannot emit: one that is not `partial`, and one that does not name exactly one memento interface, <xref:YAF.Domain.Mementos.IEntityMemento> or an interface that derives from it, in its base list. A class that names one is reported once for each child memento interface, the item type of a collection (`IList<Seat.IMemento> Seats { get; }`) or the return type of a factory (`Seat.IMemento NewSeat()`) of that memento interface, that no `[MementoData]` class of the same project implements. A child member that the class implements itself, in its other partial part, needs no such class. The generator skips such a class, or such a child member. Only reported in a project that references `YAF.Persistence.EfCore`.

**Example.** A data class `SessionData` declared as `[MementoData] public class SessionData : Session.IMemento` is reported because it is not `partial`. Declared `partial`, it is reported while `Session.IMemento` has `IList<Seat.IMemento> Seats { get; }` and the project has no `[MementoData]` class for `Seat.IMemento`.

**How to fix it.** Declare the class `partial` and let it name exactly one memento interface. Give each child memento interface its own `[MementoData]` partial class in the same project, or implement the child member in the class's other partial part. See [Domain](domain.md#mementos) for memento interfaces.

## YAF2011

**Aggregate version set outside persistence.** Warning. Message: "IAggregateStateSync.SyncVersion is called in '{0}'; only the YAF.Persistence packages set an aggregate's version", with the name of the calling assembly.

**What it reports.** Each call of `SyncVersion` of <xref:YAF.Domain.IAggregateStateSync>, on a value of that interface or through a cast to it, in a project whose assembly name does not start with `YAF.Persistence.`. After each flush the unit of work copies the saved version into the aggregate; no other code sets it. The concurrency check does not trust a version set this way, so a forged version makes the next save fail. Generated code is not reported.

**Example.** `((IAggregateStateSync)session).SyncVersion(version)` in an application or test project is reported. The same call in `YAF.Persistence.EfCore` is not.

**How to fix it.** Remove the call; the version comes from the save. `YAF2011` is a warning so that an app with a reason can quieten it. Where a call is deliberate, as in a test that proves that a forged version is refused, set YAF2011's severity to `none` in an `.editorconfig` section for that one file, with a comment that says why.

## YAF2012

**Memento names no data subject.** Error. Message: "'{0}' {1}", with the memento interface and what is wrong:

- "holds personal data in '…' but names no data subject";
- "is marked [NoDataSubject] without a reason".

**What it reports.** A memento interface, one that derives from <xref:YAF.Domain.Mementos.IEntityMemento>, with a property classified `[PersonalData]` or `[SensitivePersonalData]`, on itself or on its type, declared or inherited, that neither implements <xref:YAF.Domain.Mementos.IDataSubjectOwnedMemento> nor is marked <xref:YAF.Domain.Mementos.NoDataSubjectAttribute>. Also a `[NoDataSubject]` whose reason is empty or white space, reported at the attribute. Without one of the two the field protector cannot choose the key of a protected member. A child memento is checked on its own: the data subject of its aggregate is not its own. Generated code is not reported. Only reported in a project that references `YAF.Domain`.

**Example.** A memento interface `Speaker.IMemento` with a `[PersonalData]` property `Email` is reported and names `Email`. It is not reported once it also implements `IDataSubjectOwnedMemento`.

**How to fix it.** Implement `IDataSubjectOwnedMemento` in the memento interface, so that its personal members are encrypted with the data subject's key and erased with it. If the data belongs to no single person, mark the interface `[NoDataSubject]` with the reason; its protected members are then encrypted with the key ring, and the reason is listed in the data inventory.

## YAF3001

**Error created outside an error catalogue.** Error. Message: "'{0}' is created outside the initialiser of a static field of type Error or ErrorDescriptor of an IErrorCatalog type".

**What it reports.** `new Error(…)`, `new ErrorDescriptor(…)` or a call of one of the nine factories of <xref:YAF.Core.Results.Error> (`Error.Validation`, `Error.NotFound`, …) anywhere other than the initialiser of a static field of type `Error` or `ErrorDescriptor` of a type that implements <xref:YAF.Core.Results.IErrorCatalog>. Errors created by an `ErrorDescriptor` through `ToError`, `With` or `At`, and generated code, are not reported.

**Example.** `return Error.Conflict("Session has no free seats.");` inside a method is reported. A static field of the catalogue initialised by a factory is not:

[!code-csharp[](../../tests/Core.Tests/Results/ErrorFactoryTests.cs#catalogue)]

**How to fix it.** Declare the error once, as a `static readonly ErrorDescriptor` field of the nested `Errors` class of the type that returns it, initialised by the factory of its kind. Return the field, or an error created from it with `With` or `At`. See [Results and errors](results-and-errors.md#error-catalogues).

## YAF3002

**Two errors have the same code.** Error. Message: "The code '{0}' of error '{1}' is also the code of '{2}'".

**What it reports.** Two or more catalogue fields that have the same code in one compilation. A field declared with a factory of `Error` has a default code or a code given by <xref:YAF.Core.Results.ErrorCodeAttribute>. A field initialised by `new ErrorDescriptor(…)`, or by the target-typed `new(…)`, has its constant `Code` argument as its code, which needs no `YafServiceCode`; a field whose `Code` argument is not a constant is not checked. Codes of both kinds are compared with each other. Each of the fields is reported. Clients match on codes, so each code is declared once.

**Example.** A field `NotFound` of `Session.Errors` with the attribute `[ErrorCode("catalog.session.missing")]` and a field `Missing` of the same catalogue, whose default code with `YafServiceCode` `catalog` is also `catalog.session.missing`, are both reported. Removing the attribute, or pinning a different code, clears the diagnostic.

**How to fix it.** Rename one of the fields, or give it a different code with `[ErrorCode]`. Mind that a rename changes a default code that clients may already depend on: pin the old code with `[ErrorCode]` on the field that keeps it. For a field initialised by `new ErrorDescriptor(…)`, or by the target-typed `new(…)`, change its `Code` argument instead.

An analyzer sees one compilation only. The same code declared in two assemblies of a service is caught by the service's approval test of its error catalogue, not by `YAF3002`.

## YAF3003

**Message placeholder without an argument.** Warning. Message: "The placeholder '{0}' of the message template of '{1}' has no argument", with the placeholder in braces, for example '{Capacity}'.

**What it reports.** A call `descriptor.With((name, value), …)` that passes no argument for a `{Name}` placeholder of the descriptor's message template. A placeholder without an argument stays in the message as it is. Names are compared case-sensitively. The analyzer checks a call only when the descriptor is a field declared in the same compilation, its template is a constant and every argument name is a constant; other calls are not reported. The template of a field initialised by `new ErrorDescriptor(…)` is the argument for the parameter `MessageTemplate`, so named arguments in any order are read as well.

**Example.** For a descriptor with the template "Session has no free seats (capacity {Capacity})." the call `Full.With(("Seats", 40))` is reported, and so is `Full.With(("capacity", 40))`. Passing `("Capacity", 40)` fills the placeholder:

[!code-csharp[](../../tests/Core.Tests/Results/ErrorDescriptorTests.cs#fill-arguments)]

**How to fix it.** Pass an argument with the exact name of each placeholder, or correct the placeholder in the template.

## YAF3004

**Error code cannot be computed or is invalid.** Error. Message: "The code of error '{0}' {1}", where the second part says what is wrong:

- "needs the MSBuild property YafServiceCode, which is missing";
- "needs the MSBuild property YafServiceCode to match [a-z0-9_]+, but it is '…'";
- "is '…', which is not lower-case [a-z0-9_.], starts or ends with a dot, or is longer than 100 characters".

**What it reports.** A factory call that initialises a catalogue field and needs a default code while the project's `YafServiceCode` is missing or is not one segment of `[a-z0-9_]`. Also such a field whose default code or `[ErrorCode]` code breaks the rules for codes: lower-case `[a-z0-9_.]`, not starting or ending with a dot, at most 100 characters. Also a `new ErrorDescriptor(…)`, or a target-typed `new(…)`, that initialises a catalogue field with a constant `Code` argument that breaks those rules. Such a code is used as it is and needs no `YafServiceCode`; a `Code` argument that is not a constant is not checked.

**Example.** In a project without `YafServiceCode`, `Error.NotFound("Session was not found.")` on a catalogue field with no `[ErrorCode]` is reported; with `<YafServiceCode>catalog</YafServiceCode>` its code is `catalog.session.not_found`. The same field with `[ErrorCode("Catalog.Session.Missing")]` is reported in any project, because of its capitals, and so is a field initialised by `new ErrorDescriptor("Catalog.Session.Missing", ErrorKind.NotFound, "Session was not found.")`.

**How to fix it.** Set `<YafServiceCode>` in the project file to one lower-case segment, for example `catalog` (see [Results and errors](results-and-errors.md#configuration)). Correct an `[ErrorCode]` code, or the `Code` argument of `new ErrorDescriptor(…)`, to the rules above. A default code that breaks them, for example one longer than 100 characters, is fixed with a shorter field or type name, or with an `[ErrorCode]` code.

## YAF3005

**Error registry cannot list a catalogue field.** Error. Message: "The error registry cannot list the catalogue field '{0}'; make the field and its catalogue public or internal, outside a generic type".

**What it reports.** In a project with a valid `YafServiceCode`, a static field of type `Error` or `ErrorDescriptor` of an <xref:YAF.Core.Results.IErrorCatalog> type that the generated error registry cannot name: a field that is not public or internal, a field of a private catalogue (or of a catalogue nested in a private type), or a field of a catalogue inside a generic type. The registry lists every other catalogue field, those of type `Error` as a descriptor with their message as the template. A field it cannot name would be missing from the service's error catalogue, from `GET /errors` and from the approval test of the catalogue, while clients can still receive its code.

**Example.** A catalogue `private sealed class Errors : IErrorCatalog` nested in `Session` is reported on each of its fields, and so is a `public static readonly ErrorDescriptor` field of the `Errors` class nested in a generic `Holder<T>`. The same catalogue declared `internal`, outside the generic type, is listed.

**How to fix it.** Make the field and its catalogue `internal` or `public`, and move a catalogue out of a generic type.

## YAF4001

**Request result type is not a result.** Error. Message: "The request '{0}' has the result type '{1}', which is neither Result nor Result<T>".

**What it reports.** A class or struct that implements <xref:YAF.Application.IRequest%601>, directly or through <xref:YAF.Application.ICommand%601> or <xref:YAF.Application.IQuery%601>, with a result type that is neither <xref:YAF.Core.Results.Result> nor <xref:YAF.Core.Results.Result%601>. Middleware inspects the outcome of every request, so every request returns a result. An interface, which passes its result type on to the types that implement it, a result type that is a type parameter, as in an open generic request base such as `AuditedQuery<T> : IQuery<T>` whose closed subtypes are checked instead, a stream query (<xref:YAF.Application.IStreamQuery%601>), which is not a request, and generated code are not reported. Only reported in a project that references `YAF.Application`.

**Example.** A query `GetSessionTitle` declared as `IQuery<string>` is reported. Declared as `IQuery<Result<string>>`, it is not.

**How to fix it.** Declare the request as `ICommand` or `IQuery` of `Result` or `Result<T>`, and return a failure as a result with an error of a catalogue. See [Results and errors](results-and-errors.md#error-catalogues).

## YAF4002

**Dispatcher used inside a handler.** Warning. Message: "The handler '{0}' takes IDispatcher through '{1}'", with the name of the parameter, field or property.

**What it reports.** Each constructor parameter, field or property of type <xref:YAF.Application.IDispatcher> that a class or struct implementing <xref:YAF.Application.IRequestHandler%602> or <xref:YAF.Application.IDomainEventHandler%601> declares. A handler does not dispatch other requests. Entry points, such as endpoints, consumers and jobs, dispatch and are not reported, nor is generated code. Only reported in a project that references `YAF.Application`.

**Example.** A request handler `RegisterAttendeeHandler` with a constructor parameter `IDispatcher dispatcher` is reported at `dispatcher`. A minimal API endpoint that takes `IDispatcher` is not.

**How to fix it.** Compose the requests in the entry point, an endpoint, a consumer or a job, or raise a domain event.

## YAF4003

**Permission declared in no capability catalogue.** Error. Message: "No capability catalogue of this compilation declares the permission '{1}' of feature '{0}'", with the permission and the feature of the marker.

**What it reports.** Each <xref:YAF.Application.Authorization.RequiresPermissionAttribute> whose feature and permission no capability catalogue of the same project declares, also in a project that has no catalogue. A catalogue is a type that implements <xref:YAF.Application.Authorization.ICapabilityCatalog>; its pairs are read from the constant arguments of `Feature.Define` and `Permission.Define` in the initialisers of its static fields. The pair `yaf`, `cross-tenant` is always known. A name the analyzer cannot read as a constant matches every name, so nothing is reported that the catalogue might declare. Generated code is not reported. Only reported in a project that references `YAF.Application`.

**Example.** `[RequiresPermission("sessions", "archive")]` on a command is reported while the catalogue's feature `sessions` declares only `view`, `manage`, `publish` and `cancel`. Declaring `Permission.Define("archive")` in that feature clears it.

**How to fix it.** Declare the permission in the service's capability catalogue, or correct the names in the marker. See [Capabilities](authorization.md#capabilities).

An analyzer sees one compilation only. A request that names a permission of a catalogue in another project of the service is reported; declare the catalogue in the project of the requests that use it.

## YAF4004

**Execution context created outside YAF.** Error. Message: "'{0}' {1}; only YAF's entry points create an execution context", where the second part is "implements '…'" or "is created here".

**What it reports.** A class or struct that implements `IExecutionContext`, `IExecutionContextAccessor` or `ITenantScope`, once for each of them, and each `new ExecutionContextSeed(…)`. Who acts, in which tenant, is set by YAF's entry points from the request or the message: an app that creates or replaces the execution context could act as anyone, in any tenant. YAF's own assemblies are exempt by their exact names (`YAF.Application`, `YAF.Http`, `YAF.Infrastructure`, `YAF.Persistence.EfCore`, `YAF.Testing`, `YAF.Testing.Integration`); an assembly whose name only starts with `YAF.` is not. Generated code is not reported.

**Example.** A class `HeaderTenantScope : ITenantScope` in an infrastructure project is reported, and so is `new ExecutionContextSeed(…)` in a test.

**How to fix it.** Read the execution context; never create one. Take `IExecutionContextAccessor` or `ITenantScope` from the container. A test of application code uses <xref:YAF.Testing.FakeExecutionContext>; an integration test acts through the factory's `client.As` or `SeedAsync` (see [Integration tests](testing.md#integration-tests)); a design-time context factory calls `AddYafDesignTimeContext()` (see [Migrations](persistence.md#migrations)). A test that must create a context, because no fake gives the one it needs, sets YAF4004's severity to `none` in an `.editorconfig` section for that one file, with a comment that says why.

## YAF4005

**Two handlers for one request.** Error. Message: "The request '{0}' is handled by '{1}' and also by '{2}'", where the last part names every other handler.

**What it reports.** Two or more classes or structs of one project that implement <xref:YAF.Application.IRequestHandler%602> or <xref:YAF.Application.IStreamQueryHandler%602> for the same request or stream query. The dispatcher runs exactly one handler per request type. Each of the handlers is reported. Only the handlers that the generated registry registers are counted: not an abstract type, a generic type, a type nested in a generic type or a type that the whole assembly cannot access, such as a private nested class, nor a handler whose request, result or item type the whole assembly cannot access. Only reported in a project that references `YAF.Application`.

**Example.** `RegisterAttendeeHandler` and `QuickRegisterHandler`, both implementing `IRequestHandler<RegisterAttendee, Result<RegistrationId>>`, are both reported. An abstract base class that implements the contract and the one handler derived from it are one handler.

**How to fix it.** Keep one handler per request: remove the others, or give each its own request.

An analyzer sees one compilation only. The same request handled in two assemblies of a service, and a request declared in a registered assembly that no registered assembly handles, stop the host at startup instead.

## YAF5001

**Protected column read without the unprotecting helper.** Error. Message: "'{0}' is the stored text of a protected member: {1}", where the second part says what to do:

- "materialise the query with ToUnprotectedListAsync or FirstOrDefaultUnprotectedAsync, which return the clear value";
- "fill a member of the row marked [Protected] with it".

**What it reports.** A read of the stored text of a protected member, a string property whose name ends in `Protected` of a <xref:YAF.Persistence.EfCore.MementoDataAttribute> class that the generator gave protected members, in the selector of a `Queryable.Select`. The read is reported when the query that the `Select` returns does not reach `ToUnprotectedListAsync` or `FirstOrDefaultUnprotectedAsync` of <xref:YAF.Persistence.EfCore.Protection.UnprotectedQueryableExtensions>, called on it directly or after further query operators; a query kept in a variable or returned does not reach them. It is also reported when the query does reach them but the read does not fill a member of the row marked <xref:YAF.Persistence.EfCore.Protection.ProtectedAttribute>, through a constructor argument of the row with the member's name, in any case, or through an initialiser of the row. Only those helpers replace the stored text with the clear value; materialised any other way, the row holds ciphertext. A read outside a selector, as in a filter, projects nothing and is not reported. Test code is checked too: a test that checks the stored text reads it with SQL. Generated code is not reported. Only reported in a project that references `YAF.Persistence.EfCore`.

**Known limit.** The analyzer looks only at the nearest lambda around the read and only at `Select`. A read inside a nested lambda of a selector, a read in a result selector of `SelectMany`, `Join` or `GroupBy`, and a query written in query syntax are not analysed yet. Such a query that is not run through the helpers returns ciphertext without a diagnostic.

**Example.** `db.Speakers.Select(s => new SpeakerRow(s.Id, s.EmailProtected)).ToListAsync(ct)` is reported at `EmailProtected`. The same query run with `ToUnprotectedListAsync(ct)` is not reported when the row's member `Email` is marked `[Protected]`, and is reported when it is not.

**How to fix it.** Select the stored text into a member of the row type marked `[Protected]`, and materialise the query with `ToUnprotectedListAsync` or `FirstOrDefaultUnprotectedAsync`, chained on the query.

## YAF5002

**Protected member has a type that cannot be protected.** Error. Message: "'{0}' is stored protected, but its type '{1}' cannot be: use string, byte[], EmailAddress, Currency or Percentage".

**What it reports.** A property of a memento interface, one that derives from <xref:YAF.Domain.Mementos.IEntityMemento>, that is stored protected but has a type the generated code cannot convert to bytes and back. A member is stored protected when it is classified `[SecretData]`, `[SensitivePersonalData]` or `[PersonalData]`, on itself or on its type, unless it is only `[PersonalData]` and marked `[StoredInClear]`. The generated code converts the value to UTF-8 bytes without reflection, and can do so for `string`, `byte[]` and the single-value value objects <xref:YAF.Domain.ValueObjects.EmailAddress>, <xref:YAF.Domain.ValueObjects.Currency> and <xref:YAF.Domain.ValueObjects.Percentage>, nullable or not. Only reported in a project that references `YAF.Domain`.

**Example.** A memento property `DateOnly BirthDate` classified `[SensitivePersonalData]` is reported. A `[PersonalData]` property `EmailAddress Email` is not.

**How to fix it.** Store the member as one of the supported types, or split it into such members.

## YAF6001

**Message transport used outside infrastructure and adapters.** Error. Message: "'{0}' uses the message transport; publish through the outbox and consume through an integration event handler", with the type that uses it.

**What it reports.** Each use of <xref:YAF.Infrastructure.Messaging.Transports.IMessageTransport> itself: as the type of a parameter, field, property, local or return value, through `var`, as a type argument such as `GetRequiredService<IMessageTransport>()` or a keyed lookup, and each use of one of its members. Nothing is published to a broker or read from one past the outbox and the consumer runtime, which keep a message and the state change that caused it together and apply each message once. The message types, such as `OutgoingMessage`, are not the transport and are not reported, nor is a test that drives a host through `factory.Messaging` or `MessagingOperations`. Generated code is not reported. Only reported in a project that references `YAF.Infrastructure`.

Four rules, and no other, exempt a use:

1. the assembly is named exactly `YAF.Infrastructure` or `YAF.Testing.Integration`, or its name starts with `YAF.Messaging.`, as a transport adapter's does;
2. the use is inside a type that implements `IMessageTransport`: an own transport, a decorator or a test double;
3. the use is inside a type that derives from <xref:YAF.Testing.Integration.TransportConformance>, the conformance tests of a transport;
4. the assembly is one that the referenced `YAF.Infrastructure` grants its internals to, such as YAF's own `Infrastructure.Tests`.

Rules 1 and 4 go by the assembly's simple name, and YAF's assemblies are not strong-named, so an app's assembly that takes one of these names is exempt too. The diagnostic keeps application code from the transport by mistake; it is no boundary against a project that renames itself.

**Example.** A handler `NotifyHandler(IMessageTransport transport)` that calls `transport.PublishAsync(message, ct)` is reported at `IMessageTransport` and at `PublishAsync`. The `CreateTransportAsync` of a class that derives from `TransportConformance` resolves the keyed transport and is not reported; a helper class next to it that does the same is.

**How to fix it.** Publish an integration event through the outbox and consume it with an integration event handler. A test publishes, delivers and waits through `factory.Messaging`. An own transport implements `IMessageTransport` and registers itself under its key from inside that type, such as from a static `Register(IServiceCollection services)` method of it: the same registration in the app's `Add*` extension is reported. Its tests derive from the conformance suite.

## YAF8001

**Data access or domain type injected into an endpoint.** Warning. Message: "The endpoint '{0}' takes '{1}', a data access or domain type; send a request through IDispatcher instead", with the endpoint's class and the parameter's type.

**What it reports.** A parameter of an endpoint whose type is one of these:

- a type that derives from `DbContext`;
- <xref:YAF.Domain.IAggregateRoot> or a type that implements it;
- a type declared in `YAF.Domain` or in an assembly whose name ends in `.Domain`;
- a type whose name ends in `Repository`;
- an array, a `Nullable<T>` or another generic type whose element type or one of whose type arguments is one of the above, at any depth.

An endpoint is a controller, a class that derives from `ControllerBase`, or a class that implements <xref:YAF.Http.MinimalApis.IEndpoint>. Of a controller the constructors and the public instance methods not marked `[NonAction]` are checked; of an `IEndpoint` class the constructors, the methods other than the static `Map`, the lambdas and the local functions. An endpoint binds, builds the request, sends it and maps the result. Data access or domain code in it bypasses the authorization, validation, transaction and audit of the pipeline. A typed id is a route value and is not reported, nor is generated code.

**Example.** A controller `SessionsController(IDispatcher dispatcher, ISessionRepository sessions)` is reported at `sessions`, and so is a minimal API handler with a parameter `CatalogDbContext db`. Where `Session` is an aggregate, action parameters of type `Session`, `Session[]` and `List<Session>` are reported, and so is one of type `AggregateVersion?`. Parameters of type `IDispatcher`, `SessionId?` and `List<int>` are not.

**How to fix it.** Take <xref:YAF.Application.IDispatcher>, send a request and let its handler use the repository, the `DbContext` or the aggregate. Bind the body to a contract type of the endpoint or to the request, not to a domain type.

## YAF8002

**Controller action's request cannot be determined.** Error. Message: "The action '{0}' does not send exactly one request of a sealed type; name it with [Dispatches(typeof(...))], or declare the action's access with an authorization attribute if it dispatches none".

**What it reports.** An action of a controller derived from <xref:YAF.Http.Controllers.YafControllerBase> for which the source generator cannot tell which request it sends. The check at the edge is derived from the marker of that request; without the request the action would have no such check and be denied. The generator finds the request only when the action's body calls exactly one of the `Send` methods of `YafControllerBase`, once and not inside a lambda or local function, with a request whose static type is a sealed class or a struct that the whole assembly can access, and when no other action of the controller has the same name.

Not reported is an action that names its request with <xref:YAF.Http.Controllers.DispatchesAttribute>, or that has an authorization attribute, such as <xref:YAF.Http.Authorization.RequirePermissionAttribute> or `[Authorize]`, on itself or on its controller. As in ASP.NET Core MVC, some public methods are no actions and need neither: a method marked `[NonAction]`, an override of a member of `object`, such as `ToString`, and the implementation of `IDisposable.Dispose`. A public `Dispose` that implements nothing is an action, and so is a `new` method that hides one of these. An abstract controller, and one that generated code cannot name, such as a private or generic one, are not checked.

**Example.** `public IActionResult Ping() => Ok();` is reported, because it sends nothing. So is an action that sends a `GetSessionQuery` in one branch and a `DeleteSessionCommand` in the other, and one that passes `Send` a variable declared as `IRequest<Result>`. `Get(int id, CancellationToken ct) => Send(new GetSessionQuery(id), ct)`, with a sealed `GetSessionQuery`, is not.

**How to fix it.** Let the action send one request of a sealed type, in one `Send` call, and split an action that sends two different requests. Where the request is built elsewhere, name its type with `[Dispatches(typeof(DeleteSessionCommand))]`. Give an action that sends no request an authorization attribute, for example `[RequirePermission("sessions", "export")]`, and mark a public helper method `[NonAction]`.

## YAF8003

**System-only request mapped to an endpoint.** Error. Message: "The request '{0}' is [SystemOnly] and cannot be mapped to an endpoint; only the service's system actor sends it".

**What it reports.** Each place where an endpoint names a request marked <xref:YAF.Application.Authorization.SystemOnlyAttribute>:

- the type argument of a `MapYaf*` helper of <xref:YAF.Http.MinimalApis.YafRouteBuilderExtensions>;
- the type argument of `.Dispatches<TRequest>()`;
- the request a controller passes to a `Send` method of <xref:YAF.Http.Controllers.YafControllerBase>;
- the type that `[Dispatches(typeof(…))]` names.

Only consumers, jobs, cron handlers and process managers send such a request; an endpoint would expose it to callers. The host also refuses to start with such an endpoint. Generated code is not reported.

**Example.** For a command `PurgeSessionsCommand` marked `[SystemOnly]`, `routes.MapYafPost<PurgeSessionsCommand>("/sessions/purge", …)` is reported, and so is a controller action that calls `SendNoContent(new PurgeSessionsCommand(), ct)`. The same calls with a request marked `[UserScoped]` are not.

**How to fix it.** Remove the endpoint and send the request from a consumer, a job, a cron handler or a process manager. If callers may start the work, give them a request of their own with the marker that says who may send it. See [Markers](authorization.md#markers).

## YAF10001

**IConfiguration injected outside a composition root.** Error. Message: "The constructor of '{0}' takes '{1}'; inject IOptions<T> or IOptionsMonitor<T> instead", with the type and the parameter's type.

**What it reports.** Each parameter of type `IConfiguration`, or of a type that implements it such as `IConfigurationSection`, of a constructor that a container can call: a public or internal instance constructor, primary constructors included. Typed options are the only way a service reads its configuration. A method such as an `Add*` extension, top-level statements and a lambda, such as one passed to `Configure`, read the configuration where the host is composed and are not reported. Neither is a private or protected constructor, which a container does not call, nor generated code. Only reported in a project that references `Microsoft.Extensions.Configuration.Abstractions`.

**Example.** A handler `internal sealed class PublishSessionHandler(IConfiguration configuration)` is reported at `configuration`, and so is a public constructor that takes an `IConfigurationSection`. An extension `AddCatalogInfrastructure(this IHostApplicationBuilder builder)` that reads `builder.Configuration` is not.

**How to fix it.** Declare an options class for the setting, register it with `AddYafOptions<T>(section)` in the service's `Add*` extension, so that it is validated at startup, and inject `IOptions<T>` or `IOptionsMonitor<T>`. A value the composition root needs once, such as a connection string, is read there and passed on.

## YAF12001

**LogProperties on an unclassified type.** Error. Message: "The type '{0}' is logged with [LogProperties] and has unclassified properties: {1}", with the type and the names of its unclassified properties.

**What it reports.** A parameter marked `[LogProperties]` (`Microsoft.Extensions.Logging`), usually of a `[LoggerMessage]` method, whose type carries no data classification and has a public instance property, its own or inherited, that the logging generator would log and that is:

- not classified itself, and not of a classified type: a classification on a type applies to every member of that type;
- not marked `[LogPropertyIgnore]`;
- not of a kind that defaults to `Internal`: a number, a boolean, a date or time (`DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`), an enum or a typed id, or their nullable forms.

The redactor can only honour a classification that is there, so an unclassified property would be logged as it is. A string is not one of the kinds that default to `Internal`. Generated code is not reported. Only reported in a project that references `Microsoft.Extensions.Telemetry.Abstractions`, which declares `[LogProperties]`.

**Example.** A `[LoggerMessage]` method with a parameter `[LogProperties] Attendee attendee`, where `Attendee` has an unclassified `string Email`, is reported and names `Email`. The same parameter is not reported when `Attendee` is classified, when `Email` carries a classification attribute or `[LogPropertyIgnore]`, or when every property is a number, a date, an enum or a typed id.

**How to fix it.** Classify the type, or each property the generator logs, with a classification attribute of `YAF.Core.Classification`, such as `[PersonalData]`, `[SecretData]` or `[InternalData]`. Exclude a property that does not belong in a log with `[LogPropertyIgnore]`. Better still, log the names, ids and error codes the record needs, not the object.
