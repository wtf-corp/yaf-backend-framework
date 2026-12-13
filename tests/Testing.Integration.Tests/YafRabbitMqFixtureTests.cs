using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using YAF.Testing.Integration;

namespace Testing.Integration.Tests;

// A class fixture, as in PostgreSqlFixtureTests: the class is its own xUnit collection, so its tests share one broker.
[Trait("Category", "Docker")]
public sealed class YafRabbitMqFixtureTests(YafRabbitMqFixture fixture) : IClassFixture<YafRabbitMqFixture>
{
    [Fact]
    public async Task Fixture_StartsABrokerThatAcceptsAConnection()
    {
        var factory = new ConnectionFactory { Uri = new Uri(fixture.ConnectionString) };

        var connection = await factory.CreateConnectionAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        await using (connection.ConfigureAwait(true))
        {
            var channel = await connection.CreateChannelAsync(cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);
            await using (channel.ConfigureAwait(true))
            {
                var queue = await channel.QueueDeclareAsync(
                    "fixture-accepts-a-connection",
                    durable: false,
                    exclusive: true,
                    autoDelete: true,
                    cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true);

                queue.QueueName.Should().Be("fixture-accepts-a-connection");
            }
        }
    }

    // Testcontainers' module defaults to the password "rabbitmq"; the fixture generates one, as YafPostgreSqlFixture does.
    [Fact]
    public void Password_IsNotTheModulesDefault()
    {
        var password = new Uri(fixture.ConnectionString).UserInfo.Split(':')[1];

        password.Should().NotBeNullOrEmpty().And.NotBe("rabbitmq");
    }

    [Fact]
    public async Task Dispose_RemovesTheContainer()
    {
        var own = new YafRabbitMqFixture();
        await own.InitializeAsync().ConfigureAwait(true);
        var factory = new ConnectionFactory { Uri = new Uri(own.ConnectionString) };

        await own.DisposeAsync().ConfigureAwait(true);

        var connect = () => factory.CreateConnectionAsync(TestContext.Current.CancellationToken);
        await connect.Should().ThrowAsync<BrokerUnreachableException>().ConfigureAwait(true);
    }
}
