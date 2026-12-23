namespace YAF.Application.Telemetry;

/// <summary>
/// The names of YAF's activity sources, meters, spans and metrics, the ids of its log events, and the event-id range of each package
/// (<c>12</c> §4–5, ADR-0016 rule 9). The code takes its names from here, and the telemetry reference is generated from <see cref="All"/>, so
/// the documentation cannot drift. A name or an id here is a public contract: changing one is a breaking change.
/// </summary>
/// <remarks>
/// Event-id ranges: <c>YAF.Application</c> 1001–1999, <c>YAF.Persistence.EfCore*</c> 2001–2999, <c>YAF.Http*</c> 3001–3999, security
/// events 4001–4999, <c>YAF.Infrastructure</c> 5001–5999, <c>YAF.Messaging.RabbitMq</c> 6001–6999; the rest are reserved. Each source
/// and meter is created with its package's version and <see cref="SchemaUrl"/>.
/// </remarks>
public static class TelemetryCatalog
{
    /// <summary>The schema URL of the OpenTelemetry semantic conventions the sources and meters follow (version 1.37.0).</summary>
    public const string SchemaUrl = "https://opentelemetry.io/schemas/1.37.0";

    /// <summary>The activity source and meter of <c>YAF.Application</c>.</summary>
    public const string ApplicationSource = "YAF.Application";

    /// <summary>The activity source and meter of <c>YAF.Persistence.EfCore</c>.</summary>
    public const string PersistenceEfCoreSource = "YAF.Persistence.EfCore";

    /// <summary>The meter of <c>YAF.Infrastructure</c>.</summary>
    public const string InfrastructureSource = "YAF.Infrastructure";

    /// <summary>The activity source of <c>YAF.Infrastructure</c>'s messaging: the spans of publishing and processing integration events.</summary>
    public const string InfrastructureMessagingSource = "YAF.Infrastructure.Messaging";

    /// <summary>The activity source of <c>YAF.Infrastructure</c>'s jobs: the spans of running a job and triggering a cron occurrence.</summary>
    public const string InfrastructureJobsSource = "YAF.Infrastructure.Jobs";

    /// <summary>The owner of the security events' range (4001–4999), whichever package records them; also their logger category.</summary>
    public const string Security = "YAF.Security";

    /// <summary>Span <c>yaf.request {RequestName}</c>: a request in the pipeline.</summary>
    public const string RequestSpan = "yaf.request";

    /// <summary>Span <c>yaf.uow</c>: a unit of work.</summary>
    public const string UnitOfWorkSpan = "yaf.uow";

    /// <summary>Span <c>yaf.domain_event {EventName}</c>: the handlers of one domain event.</summary>
    public const string DomainEventSpan = "yaf.domain_event";

    /// <summary>Span <c>yaf.audit.seal</c>: one run of the audit chain sealer, with attribute <c>yaf.audit.sealed_rows</c>.</summary>
    public const string AuditSealSpan = "yaf.audit.seal";

    /// <summary>Span <c>send {topic}</c> (producer): the outbox relay publishes one integration event, linked to the trace that wrote the row.</summary>
    public const string SendSpan = "send";

    /// <summary>Span <c>process {queue}</c> (consumer): one delivery of an integration event, linked to the producer context of its envelope.</summary>
    public const string ProcessSpan = "process";

    /// <summary>Span <c>yaf.job {JobName}</c>: one attempt of a job, with attribute <c>yaf.job.attempt</c>, linked to the trace that scheduled it.</summary>
    public const string JobSpan = "yaf.job";

    /// <summary>Span <c>yaf.cron {JobName}</c>: the trigger of one cron occurrence, with attribute <c>yaf.cron.scheduled_for</c>.</summary>
    public const string CronSpan = "yaf.cron";

    /// <summary>Histogram (s): how long requests take in the pipeline.</summary>
    public const string RequestDurationMetric = "yaf.request.duration";

    /// <summary>Counter: authorization decisions by outcome.</summary>
    public const string AuthzDecisionsMetric = "yaf.authz.decisions";

    /// <summary>Counter: security events by type and severity.</summary>
    public const string SecurityEventsMetric = "yaf.security.events";

    /// <summary>Counter: units of work retried after a transient store failure.</summary>
    public const string UnitOfWorkRetriesMetric = "yaf.uow.retries";

    /// <summary>Counter: field protection operations by purpose.</summary>
    public const string CryptoOperationsMetric = "yaf.crypto.operations";

    /// <summary>Gauge: protected values still to be re-encrypted under the current keys, by purpose.</summary>
    public const string CryptoReEncryptRemainingMetric = "yaf.crypto.reencrypt.remaining";

    /// <summary>Gauge: audit rows committed and not yet linked into the chain.</summary>
    public const string AuditUnsealedMetric = "yaf.audit.unsealed";

    /// <summary>Gauge (s): the age of the oldest unsealed audit row.</summary>
    public const string AuditSealLagMetric = "yaf.audit.seal.lag";

    /// <summary>Counter: audit chains verified.</summary>
    public const string AuditChainVerifiedMetric = "yaf.audit.chain.verified";

    /// <summary>Counter: audit chains found broken.</summary>
    public const string AuditChainBrokenMetric = "yaf.audit.chain.broken";

    /// <summary>Counter: results of idempotent commands replayed for a repeated key, by request name.</summary>
    public const string IdempotencyReplayedMetric = "yaf.idempotency.replayed";

    /// <summary>Counter: idempotency keys refused as reused by another request, payload or actor (<c>core.idempotency.key_reused</c>), by request name.</summary>
    public const string IdempotencyConflictsMetric = "yaf.idempotency.conflicts";

    /// <summary>Gauge: outbox rows not yet published, by context.</summary>
    public const string OutboxPendingMetric = "yaf.outbox.pending";

    /// <summary>Gauge (s): the age of the oldest unpublished outbox row, by context.</summary>
    public const string OutboxLagMetric = "yaf.outbox.lag";

    /// <summary>Counter: integration events published from the outbox, by type.</summary>
    public const string OutboxPublishedMetric = "yaf.outbox.published";

    /// <summary>Counter: failed attempts to publish an outbox row, by type.</summary>
    public const string OutboxFailedMetric = "yaf.outbox.failed";

    /// <summary>Counter: outbox rows parked after their last attempt, by type.</summary>
    public const string OutboxParkedMetric = "yaf.outbox.parked";

    /// <summary>Counter: deliveries the inbox recognised as already handled, by consumer.</summary>
    public const string InboxDuplicatesMetric = "yaf.inbox.duplicates";

    /// <summary>Histogram (s): how long a consumer takes to process a delivery, by consumer and outcome.</summary>
    public const string MessagingProcessDurationMetric = "yaf.messaging.process.duration";

    /// <summary>Counter: deliveries acknowledged without a handler, by type and reason.</summary>
    public const string MessagingIgnoredMetric = "yaf.messaging.ignored";

    /// <summary>Counter: deliveries dead-lettered, by type and reason.</summary>
    public const string MessagingDeadLetteredMetric = "yaf.messaging.dead_lettered";

    /// <summary>Gauge: jobs pending, due or not, by queue.</summary>
    public const string JobsPendingMetric = "yaf.jobs.pending";

    /// <summary>Gauge (s): how long the oldest due job has waited, by queue and job name.</summary>
    public const string JobsLagMetric = "yaf.jobs.lag";

    /// <summary>Histogram (s): how long one attempt of a job takes, by queue and job name.</summary>
    public const string JobsDurationMetric = "yaf.jobs.duration";

    /// <summary>Counter: failed attempts of a job, by queue and job name.</summary>
    public const string JobsFailedMetric = "yaf.jobs.failed";

    /// <summary>Counter: jobs parked after their last attempt, by queue and job name.</summary>
    public const string JobsParkedMetric = "yaf.jobs.parked";

    /// <summary>Counter: cron occurrences triggered, by job name.</summary>
    public const string CronTriggeredMetric = "yaf.cron.triggered";

    /// <summary>Counter: cron occurrences recorded as skipped, by job name.</summary>
    public const string CronSkippedMetric = "yaf.cron.skipped";

    /// <summary>Log event: a request enters the pipeline.</summary>
    public const int Handling = 1001;

    /// <summary>Log event: a request succeeded.</summary>
    public const int Handled = 1002;

    /// <summary>Log event: a request failed, with its error codes.</summary>
    public const int Failed = 1003;

    /// <summary>Log event: a request marked <c>[LogPayload]</c>, through the redacting formatter.</summary>
    public const int Payload = 1004;

    /// <summary>Log event: a startup check failed.</summary>
    public const int StartupCheckFailed = 1005;

    /// <summary>Log event: a reload of reloadable options failed validation; the previous value stays.</summary>
    public const int OptionsReloadRejected = 1006;

    /// <summary>Log event: an unsafe option is switched on.</summary>
    public const int UnsafeOptionActive = 1007;

    /// <summary>Log event: options registered through <c>AddYafOptions</c> failed validation at startup.</summary>
    public const int OptionsInvalid = 1101;

    /// <summary>Log event: a unit of work is retried after a transient store failure.</summary>
    public const int Retry = 2001;

    /// <summary>Log event: domain events kept raising events beyond the round limit.</summary>
    public const int DepthExceeded = 2002;

    /// <summary>Log event: the migrator migrated a database.</summary>
    public const int Migrated = 2003;

    /// <summary>Log event: migrating a database failed.</summary>
    public const int MigrationFailed = 2004;

    /// <summary>Log event: migrating a database was cancelled.</summary>
    public const int MigrationCancelled = 2005;

    /// <summary>Log event: row-level security is not enforced.</summary>
    public const int RowLevelSecurityNotEnforced = 2006;

    /// <summary>Log event: a run of the audit chain sealer failed.</summary>
    public const int SealerFailed = 2007;

    /// <summary>Log event: the head of a tenant's audit chain after a seal.</summary>
    public const int AuditChainHead = 2008;

    /// <summary>Log event: the number of protected values still to be re-encrypted.</summary>
    public const int ReEncryptionRemaining = 2009;

    /// <summary>Log event: storing a security event in the security events table failed.</summary>
    public const int SecurityEventStoreFailed = 2010;

    /// <summary>Log event: a monthly partition was created.</summary>
    public const int PartitionCreated = 2011;

    /// <summary>Log event: a monthly partition was dropped.</summary>
    public const int PartitionDropped = 2012;

    /// <summary>Log event: how the outbox relay of a context is woken, by notifications on the direct connection or by polling only.</summary>
    public const int OutboxWakeUpMode = 2013;

    /// <summary>Log event: the outbox listener lost its connection or failed; it listens again, and the relay keeps polling.</summary>
    public const int OutboxListenerFailed = 2014;

    /// <summary>Log event: how the job runners are woken, by notifications on the direct connection or by polling only.</summary>
    public const int JobsWakeUpMode = 2015;

    /// <summary>Log event: the jobs listener lost its connection or failed; it listens again, and the runners keep polling.</summary>
    public const int JobsListenerFailed = 2016;

    /// <summary>Log event: how singleton workers are locked, by a session advisory lock on the direct connection or by a lease row.</summary>
    public const int SingletonLockMode = 2017;

    /// <summary>Log event: an unhandled exception reached the HTTP boundary.</summary>
    public const int Unhandled = 3001;

    /// <summary>Log event: a bearer token was refused.</summary>
    public const int AuthnFailed = 3002;

    /// <summary>Log event: a security event of severity information.</summary>
    public const int SecurityEventInformation = 4001;

    /// <summary>Log event: a security event of severity warning.</summary>
    public const int SecurityEventWarning = 4002;

    /// <summary>Log event: a security event of severity critical.</summary>
    public const int SecurityEventCritical = 4003;

    /// <summary>Log event: a security event sink failed.</summary>
    public const int SinkFailed = 4004;

    /// <summary>Log event: a redaction key was generated for this process (Development only).</summary>
    public const int RedactionKeyGenerated = 5001;

    /// <summary>Log event: the fingerprint of the effective configuration.</summary>
    public const int ConfigurationFingerprint = 5002;

    /// <summary>Log event: the effective options.</summary>
    public const int EffectiveOptions = 5003;

    /// <summary>Log event: a random key was generated for a ring without one (Development, <c>Encryption:AllowEphemeralKey</c>).</summary>
    public const int EphemeralKeyGenerated = 5004;

    /// <summary>Log event: the outbox relay started for a context.</summary>
    public const int OutboxRelayStarted = 5005;

    /// <summary>Log event: publishing an outbox row failed; it is retried.</summary>
    public const int OutboxPublishFailed = 5006;

    /// <summary>Log event: an outbox row was parked after its last attempt.</summary>
    public const int OutboxRowParked = 5007;

    /// <summary>Log event: a run of the outbox relay failed.</summary>
    public const int OutboxRelayFailed = 5008;

    /// <summary>Log event: a delivery was acknowledged without a handler, with its reason.</summary>
    public const int MessageIgnored = 5009;

    /// <summary>Log event: a delivery was dead-lettered, with its reason.</summary>
    public const int MessageDeadLettered = 5010;

    /// <summary>Log event: an integration event handler failed; the delivery is retried.</summary>
    public const int MessageHandlerFailed = 5011;

    /// <summary>Log event: the transport's topology was checked or provisioned, with what is missing.</summary>
    public const int TopologyChecked = 5012;

    /// <summary>Log event: an integration event is published under another service's name, with the wire name and both topics.</summary>
    public const int PublishedEventOffTopic = 5013;

    /// <summary>Log event: the job runner of a queue started.</summary>
    public const int JobRunnerStarted = 5014;

    /// <summary>Log event: an attempt of a job failed; it is retried after its backoff.</summary>
    public const int JobFailed = 5015;

    /// <summary>Log event: a job was parked after its last attempt.</summary>
    public const int JobParked = 5016;

    /// <summary>Log event: a run of the job runner of a queue failed.</summary>
    public const int JobRunnerFailed = 5017;

    /// <summary>Log event: the cron trigger started.</summary>
    public const int CronTriggerStarted = 5018;

    /// <summary>Log event: a run of the cron trigger failed.</summary>
    public const int CronTriggerFailed = 5019;

    /// <summary>Log event: missed occurrences of a cron job were recorded as skipped, with their number.</summary>
    public const int CronOccurrencesSkipped = 5020;

    /// <summary>Log event: a message for a process manager was ignored, with its reason.</summary>
    public const int ProcessMessageIgnored = 5021;

    /// <summary>Log event: a singleton worker took its lock and started on this instance.</summary>
    public const int SingletonWorkerStarted = 5022;

    /// <summary>Log event: a singleton worker failed; it releases its lock and tries again.</summary>
    public const int SingletonWorkerFailed = 5023;

    /// <summary>Log event: a singleton worker lost its lock while it held it; its run is cancelled and it asks for the lock again.</summary>
    public const int SingletonWorkerLockLost = 5024;

    /// <summary>Log event: the connection to the message broker was lost, with the reason's type.</summary>
    public const int BrokerConnectionLost = 6001;

    /// <summary>Log event: the connection to the message broker recovered.</summary>
    public const int BrokerConnectionRecovered = 6002;

    /// <summary>
    /// Log event: settling a delivery failed, typically on a channel the broker closed, with the exception's type and the queue; the broker
    /// returns the message to the queue.
    /// </summary>
    public const int BrokerSettlementFailed = 6003;

    /// <summary>The event-id range of each owner, first and last id included.</summary>
    public static IReadOnlyDictionary<string, (int First, int Last)> EventIdRanges { get; } = new Dictionary<string, (int First, int Last)>
    {
        [ApplicationSource] = (1001, 1999),
        [PersistenceEfCoreSource] = (2001, 2999),
        ["YAF.Http"] = (3001, 3999),
        [Security] = (4001, 4999),
        [InfrastructureSource] = (5001, 5999),
        ["YAF.Messaging.RabbitMq"] = (6001, 6999),
    };

    /// <summary>Every source, meter, span, metric and log event, in that order; log events by id.</summary>
    public static IReadOnlyList<TelemetryCatalogEntry> All { get; } =
    [
        new("source", ApplicationSource, ApplicationSource),
        new("source", PersistenceEfCoreSource, PersistenceEfCoreSource),
        new("source", InfrastructureMessagingSource, InfrastructureMessagingSource),
        new("source", InfrastructureJobsSource, InfrastructureJobsSource),
        new("meter", ApplicationSource, ApplicationSource),
        new("meter", PersistenceEfCoreSource, PersistenceEfCoreSource),
        new("meter", InfrastructureSource, InfrastructureSource),
        new("span", RequestSpan, ApplicationSource),
        new("span", UnitOfWorkSpan, PersistenceEfCoreSource),
        new("span", DomainEventSpan, ApplicationSource),
        new("span", AuditSealSpan, PersistenceEfCoreSource),
        new("span", SendSpan, InfrastructureMessagingSource),
        new("span", ProcessSpan, InfrastructureMessagingSource),
        new("span", JobSpan, InfrastructureJobsSource),
        new("span", CronSpan, InfrastructureJobsSource),
        new("metric", RequestDurationMetric, ApplicationSource, instrument: "histogram", unit: "s"),
        new("metric", AuthzDecisionsMetric, ApplicationSource, instrument: "counter"),
        new("metric", SecurityEventsMetric, Security, instrument: "counter"),
        new("metric", UnitOfWorkRetriesMetric, PersistenceEfCoreSource, instrument: "counter"),
        new("metric", CryptoOperationsMetric, InfrastructureSource, instrument: "counter"),
        new("metric", CryptoReEncryptRemainingMetric, InfrastructureSource, instrument: "gauge"),
        new("metric", AuditUnsealedMetric, PersistenceEfCoreSource, instrument: "gauge"),
        new("metric", AuditSealLagMetric, PersistenceEfCoreSource, instrument: "gauge", unit: "s"),
        new("metric", AuditChainVerifiedMetric, PersistenceEfCoreSource, instrument: "counter"),
        new("metric", AuditChainBrokenMetric, PersistenceEfCoreSource, instrument: "counter"),
        new("metric", IdempotencyReplayedMetric, ApplicationSource, instrument: "counter"),
        new("metric", IdempotencyConflictsMetric, ApplicationSource, instrument: "counter"),
        new("metric", OutboxPendingMetric, InfrastructureSource, instrument: "gauge"),
        new("metric", OutboxLagMetric, InfrastructureSource, instrument: "gauge", unit: "s"),
        new("metric", OutboxPublishedMetric, InfrastructureSource, instrument: "counter"),
        new("metric", OutboxFailedMetric, InfrastructureSource, instrument: "counter"),
        new("metric", OutboxParkedMetric, InfrastructureSource, instrument: "counter"),
        new("metric", InboxDuplicatesMetric, InfrastructureSource, instrument: "counter"),
        new("metric", MessagingProcessDurationMetric, InfrastructureSource, instrument: "histogram", unit: "s"),
        new("metric", MessagingIgnoredMetric, InfrastructureSource, instrument: "counter"),
        new("metric", MessagingDeadLetteredMetric, InfrastructureSource, instrument: "counter"),
        new("metric", JobsPendingMetric, InfrastructureSource, instrument: "gauge"),
        new("metric", JobsLagMetric, InfrastructureSource, instrument: "gauge", unit: "s"),
        new("metric", JobsDurationMetric, InfrastructureSource, instrument: "histogram", unit: "s"),
        new("metric", JobsFailedMetric, InfrastructureSource, instrument: "counter"),
        new("metric", JobsParkedMetric, InfrastructureSource, instrument: "counter"),
        new("metric", CronTriggeredMetric, InfrastructureSource, instrument: "counter"),
        new("metric", CronSkippedMetric, InfrastructureSource, instrument: "counter"),
        Log(Handling, nameof(Handling), ApplicationSource),
        Log(Handled, nameof(Handled), ApplicationSource),
        Log(Failed, nameof(Failed), ApplicationSource),
        Log(Payload, nameof(Payload), ApplicationSource),
        Log(StartupCheckFailed, nameof(StartupCheckFailed), ApplicationSource),
        Log(OptionsReloadRejected, nameof(OptionsReloadRejected), ApplicationSource),
        Log(UnsafeOptionActive, nameof(UnsafeOptionActive), ApplicationSource),
        Log(OptionsInvalid, nameof(OptionsInvalid), ApplicationSource),
        Log(Retry, nameof(Retry), PersistenceEfCoreSource),
        Log(DepthExceeded, nameof(DepthExceeded), PersistenceEfCoreSource),
        Log(Migrated, nameof(Migrated), PersistenceEfCoreSource),
        Log(MigrationFailed, nameof(MigrationFailed), PersistenceEfCoreSource),
        Log(MigrationCancelled, nameof(MigrationCancelled), PersistenceEfCoreSource),
        Log(RowLevelSecurityNotEnforced, nameof(RowLevelSecurityNotEnforced), PersistenceEfCoreSource),
        Log(SealerFailed, nameof(SealerFailed), PersistenceEfCoreSource),
        Log(AuditChainHead, nameof(AuditChainHead), PersistenceEfCoreSource),
        Log(ReEncryptionRemaining, nameof(ReEncryptionRemaining), PersistenceEfCoreSource),
        Log(SecurityEventStoreFailed, nameof(SecurityEventStoreFailed), PersistenceEfCoreSource),
        Log(PartitionCreated, nameof(PartitionCreated), PersistenceEfCoreSource),
        Log(PartitionDropped, nameof(PartitionDropped), PersistenceEfCoreSource),
        Log(OutboxWakeUpMode, nameof(OutboxWakeUpMode), PersistenceEfCoreSource),
        Log(OutboxListenerFailed, nameof(OutboxListenerFailed), PersistenceEfCoreSource),
        Log(JobsWakeUpMode, nameof(JobsWakeUpMode), PersistenceEfCoreSource),
        Log(JobsListenerFailed, nameof(JobsListenerFailed), PersistenceEfCoreSource),
        Log(SingletonLockMode, nameof(SingletonLockMode), PersistenceEfCoreSource),
        Log(Unhandled, nameof(Unhandled), "YAF.Http"),
        Log(AuthnFailed, nameof(AuthnFailed), "YAF.Http"),
        Log(SecurityEventInformation, nameof(SecurityEventInformation), Security),
        Log(SecurityEventWarning, nameof(SecurityEventWarning), Security),
        Log(SecurityEventCritical, nameof(SecurityEventCritical), Security),
        Log(SinkFailed, nameof(SinkFailed), Security),
        Log(RedactionKeyGenerated, nameof(RedactionKeyGenerated), InfrastructureSource),
        Log(ConfigurationFingerprint, nameof(ConfigurationFingerprint), InfrastructureSource),
        Log(EffectiveOptions, nameof(EffectiveOptions), InfrastructureSource),
        Log(EphemeralKeyGenerated, nameof(EphemeralKeyGenerated), InfrastructureSource),
        Log(OutboxRelayStarted, nameof(OutboxRelayStarted), InfrastructureSource),
        Log(OutboxPublishFailed, nameof(OutboxPublishFailed), InfrastructureSource),
        Log(OutboxRowParked, nameof(OutboxRowParked), InfrastructureSource),
        Log(OutboxRelayFailed, nameof(OutboxRelayFailed), InfrastructureSource),
        Log(MessageIgnored, nameof(MessageIgnored), InfrastructureSource),
        Log(MessageDeadLettered, nameof(MessageDeadLettered), InfrastructureSource),
        Log(MessageHandlerFailed, nameof(MessageHandlerFailed), InfrastructureSource),
        Log(TopologyChecked, nameof(TopologyChecked), InfrastructureSource),
        Log(PublishedEventOffTopic, nameof(PublishedEventOffTopic), InfrastructureSource),
        Log(JobRunnerStarted, nameof(JobRunnerStarted), InfrastructureSource),
        Log(JobFailed, nameof(JobFailed), InfrastructureSource),
        Log(JobParked, nameof(JobParked), InfrastructureSource),
        Log(JobRunnerFailed, nameof(JobRunnerFailed), InfrastructureSource),
        Log(CronTriggerStarted, nameof(CronTriggerStarted), InfrastructureSource),
        Log(CronTriggerFailed, nameof(CronTriggerFailed), InfrastructureSource),
        Log(CronOccurrencesSkipped, nameof(CronOccurrencesSkipped), InfrastructureSource),
        Log(ProcessMessageIgnored, nameof(ProcessMessageIgnored), InfrastructureSource),
        Log(SingletonWorkerStarted, nameof(SingletonWorkerStarted), InfrastructureSource),
        Log(SingletonWorkerFailed, nameof(SingletonWorkerFailed), InfrastructureSource),
        Log(SingletonWorkerLockLost, nameof(SingletonWorkerLockLost), InfrastructureSource),
        Log(BrokerConnectionLost, nameof(BrokerConnectionLost), "YAF.Messaging.RabbitMq"),
        Log(BrokerConnectionRecovered, nameof(BrokerConnectionRecovered), "YAF.Messaging.RabbitMq"),
        Log(BrokerSettlementFailed, nameof(BrokerSettlementFailed), "YAF.Messaging.RabbitMq"),
    ];

    private static TelemetryCatalogEntry Log(int eventId, string name, string owner) => new("log", name, owner, eventId: eventId);
}

/// <summary>One entry of <see cref="TelemetryCatalog.All"/>; <see cref="ToString"/> is its line in <c>telemetry.approved.txt</c>.</summary>
/// <remarks>
/// It sits in the file of <see cref="TelemetryCatalog"/>, beside the only list that creates it; CA1034 keeps it from being nested.
/// </remarks>
public sealed class TelemetryCatalogEntry
{
    internal TelemetryCatalogEntry(string kind, string name, string owner, int eventId = 0, string? instrument = null, string? unit = null)
    {
        Kind = kind;
        Name = name;
        Owner = owner;
        EventId = eventId;
        Instrument = instrument;
        Unit = unit;
    }

    /// <summary><c>source</c>, <c>meter</c>, <c>span</c>, <c>metric</c> or <c>log</c>.</summary>
    public string Kind { get; }

    /// <summary>The name of the source, meter, span or metric, or the event name of the log event.</summary>
    public string Name { get; }

    /// <summary>
    /// The package that emits it; for security signals <see cref="TelemetryCatalog.Security"/>; for the sources of messaging and of jobs and
    /// their spans the source's name, <see cref="TelemetryCatalog.InfrastructureMessagingSource"/> or
    /// <see cref="TelemetryCatalog.InfrastructureJobsSource"/>. The owner of a log event is a key of <see cref="TelemetryCatalog.EventIdRanges"/>.
    /// </summary>
    public string Owner { get; }

    /// <summary>The event id of a log event; 0 for the other kinds.</summary>
    public int EventId { get; }

    /// <summary>The instrument of a metric (<c>histogram</c>, <c>counter</c>, <c>gauge</c>); <see langword="null"/> for the other kinds.</summary>
    public string? Instrument { get; }

    /// <summary>The UCUM unit of a metric; <see langword="null"/> when it has none.</summary>
    public string? Unit { get; }

    /// <summary>
    /// The entry's line: <c>source &lt;name&gt;</c>, <c>meter &lt;name&gt;</c>, <c>span &lt;name&gt;</c>,
    /// <c>metric &lt;name&gt; &lt;instrument&gt; &lt;unit&gt;</c> (<c>-</c> for no unit) or <c>log &lt;id&gt; &lt;name&gt;</c>.
    /// </summary>
    /// <returns>The line.</returns>
    public override string ToString() => Kind switch
    {
        "metric" => $"metric {Name} {Instrument} {Unit ?? "-"}",
        "log" => FormattableString.Invariant($"log {EventId} {Name}"),
        _ => $"{Kind} {Name}",
    };
}
