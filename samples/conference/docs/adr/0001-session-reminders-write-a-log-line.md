# ADR-0001 — Session reminders write a log line

> **Status** Proposed · **Date** 2026-12 · **Deciders** maintainers

## Context

The sample is copied from, so every pattern in it is the recommended one. A shortcut that cannot be avoided carries a `// SAMPLE-ONLY:` comment and an entry here (`specs/0000-framework/16-reference-sample.md` §4).

Catalog's job `catalog.send-session-reminder` reminds the people of a session a day before it starts, outside quiet hours (`16` §3, job with delay and quiet hours; `07` §1, §2). The handler calls the application port `ISessionReminders` with the job's id as idempotency key, the documented pattern for an outgoing call from a job (`07` §1.1). Before M9 the sample has no mail gateway and no notification channel to remind through, so the port needs an implementation that sends nothing. The owner chose this on 2026-12-17 (`specs/0033-m8-sample-flow/plan.md`, Q3 (a); deviation 4).

## Drivers

- The job, its scheduling and its handler show the real pattern, unchanged when a channel arrives.
- Nothing personal leaves the service or reaches a log.
- What the reminder did can be checked by a test.

## Options considered

1. **The port's implementation writes one log line with ids only** — the session's id and the idempotency key, at `Information`. Chosen: the handler keeps the call with its key, and a test reads the line.
2. **The handler records a business event `session.reminder_sent` and calls nothing** — simpler, but it does not show the idempotency key passed to an outgoing call, the pattern the job is there to show.
3. **A mail gateway in the sample now** — a channel, its configuration and its personal data before M9 brings notifications; more than the job needs.

## Decision

1. `ISessionReminders` is Catalog's application port; `SendSessionReminderHandler` calls it with the session's id and `JobContext.JobId` as idempotency key, and only for a session that is still published.
2. Catalog's infrastructure implements it with `LoggingSessionReminders` (`src/Services/Catalog/Infrastructure/Reminders/`), marked `// SAMPLE-ONLY:`. It writes event `SessionReminded` (id 10001) with the session's id and the key, and nothing else. It is registered unless the host registered an `ISessionReminders` first.
3. When a channel exists, an implementation that sends through it and passes the key on replaces it, and this record is superseded.

## Consequences

- Nobody is reminded of anything: the sample shows when and how a reminder is sent, not what it says.
- The log holds one line per reminder with two ids, which the log's retention covers.
- An app that copies the sample replaces one class; the port, the job and the scheduling stay.

## Enforcement

The comment `// SAMPLE-ONLY:` on the class; `SessionReminderTests` in `tests/Catalog/Api.IntegrationTests/Jobs/` reads the line, its key and its log scope; `CatalogLogLeaks` checks that no classified value reaches a log. Replacing the implementation when a channel arrives is left to review.

## Guidance for agents

- Do not add data to the log line; ids only.
- Do not copy `LoggingSessionReminders` into an app as a real channel.
- When the sample gets a notification channel (M9), implement `ISessionReminders` on it and supersede this record.

## Related

`specs/0000-framework/07-jobs-and-scheduling.md` §1, §1.1, §2; `16-reference-sample.md` §3, §4; `specs/0033-m8-sample-flow/plan.md` (Q3, deviation 4, T13).
