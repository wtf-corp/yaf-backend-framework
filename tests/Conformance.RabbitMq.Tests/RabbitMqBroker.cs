using RabbitMQ.Client;

namespace Conformance.RabbitMq.Tests;

// Reads the broker of YafRabbitMqFixture as the suite needs it: the ids of the messages in <queue>.dead, where the RabbitMQ transport puts
// its dead letters (06 §6.1; plan 0028, T15). The messages are taken without acknowledgement and go back to the queue when the channel
// closes, so that a later read sees them again.
internal static class RabbitMqBroker
{
    public static async ValueTask<IReadOnlyList<string>> ReadDeadLetteredIdsAsync(string connectionString, string queue, CancellationToken ct)
    {
        var factory = new ConnectionFactory { Uri = new Uri(connectionString) };
        var connection = await factory.CreateConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
            await using (channel.ConfigureAwait(false))
            {
                var ids = new List<string>();
                while (await channel.BasicGetAsync($"{queue}.dead", autoAck: false, ct).ConfigureAwait(false) is { } dead)
                {
                    ids.Add(dead.BasicProperties.MessageId ?? string.Empty);
                }

                return ids;
            }
        }
    }
}
