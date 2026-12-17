# 0033 — Follow-ups of M8's first plan: research

Third-party behaviour the plan relies on, checked on 2026-12-17.

## §1 .NET timers count whole milliseconds of `Environment.TickCount64` (T10)

Source: `src/libraries/System.Private.CoreLib/src/System/Threading/Timer.cs` in dotnet/runtime, branch `main`, read 2026-12-17.

- `TimerQueue` reads the time with `long nowTicks = Environment.TickCount64;` in `UpdateTimer` and in `FireNextTimers`, and `EnsureTimerFiresBy` computes `Environment.TickCount64 - _currentTimerStartTicks`.
- A timer's due time is converted with `(long)time.TotalMilliseconds`, and a timer is due when `nowTicks - timer._startTicks` reaches it. Start and due are whole milliseconds of that counter.

What follows for `RabbitMqSubscriptionTests.Retry_DeliversAgainAfterTheRetryDelay_WithTheCountRaised` (`tests/Messaging.RabbitMq.Tests/RabbitMqSubscriptionTests.cs` lines 38–55 at 902fc3e): the subscription waits with `Task.Delay(options.RetryDelay, time, …)` (`src/Messaging.RabbitMq/RabbitMqSubscription.cs` line 189), and with `TimeProvider.System` that is a timer of this queue. The test measures with `Stopwatch.GetTimestamp()`, a finer clock. A timer started late in one millisecond of `TickCount64` and fired at the start of the 500th one after it has run 500 counter milliseconds and up to one millisecond less on the `Stopwatch`. #1721 saw 499.7 ms. This is the likely cause; T10 proves it before it changes anything.

## §2 PostgreSQL's `idle_in_transaction_session_timeout` (T43)

Source: PostgreSQL 19 documentation, "19.11. Client Connection Defaults" (<https://www.postgresql.org/docs/current/runtime-config-client.html>, read 2026-12-17). The test fixtures run `postgres:19` and `postgres:18.6` (plan 0032, research §5).

- "Terminate any session that has been idle (that is, waiting for a client query) within an open transaction for longer than the specified amount of time." Without a unit the value is in milliseconds; zero, the default, disables it.
- The page gives the reason for the setting: an idle session in a transaction holds its locks, and an open transaction "prevents vacuuming away recently-dead tuples".
- The page does not say in so many words that the transaction is rolled back; a terminated session cannot commit, so its transaction is lost.

What follows for the article (owner's decision of 2026-12-16 on #1747): a pass of `yaf.reencrypt` runs inside the job's unit of work (`src/Persistence.EfCore/Protection/ReEncryptionJob.cs`), whose transaction stays open while the pass works in batches. Where an operator sets `idle_in_transaction_session_timeout` below the time between two statements of that transaction, the session is terminated and the pass's final commit fails. The pass is then tried again as any failed job is.

## §3 The registry mirror of CI (T5)

T5 copies the step that plan 0032's T70 put into `.github/workflows/ci.yml` (lines 32–47 at 902fc3e). What the step relies on, Docker's `registry-mirrors`, the fallback of `mirror.gcr.io` to Docker Hub and the freshness of its cache, is recorded in plan 0032's [research §5](../0032-jobs-cron-processes/research.md#5-the-registry-mirror-of-ci-2026-12-16), read on 2026-12-16. Nothing new was looked up for T5.
