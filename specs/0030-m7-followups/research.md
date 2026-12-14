# 0030 — Follow-ups of M7: research

Third-party behaviour that a verdict of [the plan](./plan.md) rests on, checked on 2026-12-14.

## 1. Concurrent publishes on one channel (RabbitMQ.Client 7.3.0)

Question (#1591, Q2): `RabbitMqPublisher.PublishBatchAsync` starts every `BasicPublishAsync` on one channel without awaiting the previous one. Is that safe?

Source read: `projects/RabbitMQ.Client/Impl/Channel.BasicPublish.cs` and `Channel.PublisherConfirms.cs` at tag `v7.3.0` of `rabbitmq/rabbitmq-dotnet-client`.

- `BasicPublishAsync` first awaits `MaybeAcquirePublisherConfirmationLockAsync`, which on a channel with publisher confirmations awaits `_confirmSemaphore.WaitAsync(cancellationToken)`.
- While it holds the lock it takes the sequence number (`MaybeStartPublisherConfirmationTracking`: `_nextPublishSeqNo`, then `_nextPublishSeqNo++`) and writes the frames (`ModelSendAsync`).
- It releases the lock in `finally` (`MaybeReleasePublisherConfirmationLock`: `_confirmSemaphore.Release()`).

So on a channel with confirmations, as every channel of `RabbitMqPublisher` is, two calls never interleave their sequence numbers or frames. The order in which waiting calls get the semaphore is not a documented promise, and nothing needs it: the relay publishes through `PublishAsync` only (`OutboxRelay.cs`), and the claim takes at most one row per tenant and key per batch. Verdict in the plan: item 47, dropped.

## 2. A publisher's nack from a full queue (RabbitMQ 4)

Question (#1591, Q1): how can a test make the broker refuse a publish, so that `PublishAsync` throws?

Source: <https://www.rabbitmq.com/docs/maxlength>. "If `overflow` is set to `reject-publish` or `reject-publish-dlx`, the most recently published messages will be discarded", and with publisher confirms "the publisher will be informed of the reject via a `basic.nack` message". The page does not say which queue types support it, so T12 uses a classic queue (`x-max-length` 1, `x-overflow` `reject-publish`) that the test declares and fills itself. Used by T12.

## 3. Blocked connections (RabbitMQ 4)

Question (#1590, Q1): is a "blocked" flag still true after the client recovers the connection?

Source: <https://www.rabbitmq.com/docs/connection-blocked>. "The broker sends a `connection.blocked` method when the connection is blocked" and "a `connection.unblocked` method when it is unblocked". A `connection.blocked` notification "is sent to publishing connections the first time RabbitMQ is low on a resource". The page does not say whether a connection made while an alarm is in effect is told at once.

What follows for T11: the flag `RabbitMqConnection` keeps belongs to the connection the broker blocked. After a recovery the client runs on a new connection, and an unblock sent to the old one may never arrive, so the flag can stay true for good and readiness stays unhealthy. T11 clears it on recovery. The cost, named in the plan's risks: a new connection that the broker blocks without telling it reads as healthy until its first publish waits.
