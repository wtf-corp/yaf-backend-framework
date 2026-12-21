# 0035 — Second follow-ups of M8: research

Checked on 2026-12-19, at 873a95d.

## §1 Two threads that create one instrument can publish it twice (T5)

Versions: target `net11.0`, runtime 11.0.1, `Microsoft.Extensions.Diagnostics.Testing` 11.0.1. Measured with a console program outside the repository, on the owner's machine; the source of the libraries was not read.

The program builds an `IMeterFactory`, starts a `MetricCollector<double>` on one histogram, creates that histogram twice through the factory with the same name, unit and description, records one value on the instrument it got, and counts the runs in which the collector holds no measurement.

| How the histogram is created twice | Runs | Runs without a measurement |
|---|---|---|
| One after the other | 2000 | 0 |
| By two threads at the same moment | 5000 | 679 |
| The same, also looking at what was published | 5000 | 326. In each of them two instruments were published and the collector held the one that was not handed out; 725 runs published two |

So:

- One after the other, the second creation gets the instrument that exists. Two creations at the same moment can each publish one.
- A `MetricCollector` keeps one instrument. When it keeps the one nobody records to, it never sees a measurement, however long the test waits.

How this meets the code: `JobsTelemetry` creates its instruments in its constructor and is built three times in one host, by `JobExecution` (`src/Infrastructure/Jobs/JobExecution.cs`), `JobRunner.ExecuteAsync` (`src/Infrastructure/Jobs/JobRunner.cs`) and `CronTrigger.NewTick` (`src/Infrastructure/Jobs/Cron/CronTrigger.cs`). The runner and the cron trigger are two hosted services that start together. `MessagingTelemetry` has the same shape: the outbox relay and `MessageDispatcher` each build one.

What is not shown yet: that this is what happened in the failures of `JobTelemetryTests`. It explains both symptoms, no measurement at once and none after 10 seconds. T5 proves it on the tests before it changes anything.
