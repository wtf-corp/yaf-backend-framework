using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using YAF.Infrastructure.Messaging;
using YAF.Infrastructure.Messaging.Transports;
using YAF.Messaging.RabbitMq;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Messaging.RabbitMq.Tests;

// 06 §6 (topology model, TopologyMode), §6.1 (topic exchange); 12 §6 (transport reachable); plan 0028, T13. A class fixture, as the
// PostgreSQL tests use: the class is its own xUnit collection, so its tests share one broker. Each test names its own service, so its
// exchange is its own.
[Trait("Category", "Docker")]
[Trait("Category", "Broker:RabbitMq")]
public sealed class RabbitMqTopologyTests(YafRabbitMqFixture broker) : IClassFixture<YafRabbitMqFixture>, IAsyncDisposable
{
    private readonly Stack<IAsyncDisposable> _owned = new();

    [Fact]
    public async Task Validate_ReportsTheMissingExchange_ProvisionCreatesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var connection = Connect(broker.ConnectionString);
        var transport = Transport(connection, "topology");

        var before = await transport.EnsureTopologyAsync(TopologyMode.Validate, ct);
        var provisioned = await transport.EnsureTopologyAsync(TopologyMode.Provision, ct);
        var after = await transport.EnsureTopologyAsync(TopologyMode.Validate, ct);

        before.Missing.Should().Equal("tests.topology.events");
        provisioned.IsComplete.Should().BeTrue();
        after.IsComplete.Should().BeTrue();
        await DeclareDurableTopicAsync("tests.topology.events", ct);
    }

    [Fact]
    public async Task Health_IsHealthyWhileConnected()
    {
        var ct = TestContext.Current.CancellationToken;
        var connection = Connect(broker.ConnectionString);
        var transport = Transport(connection, "health");

        var result = await transport.CheckHealthAsync(ct);

        result.Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task Health_IsUnhealthyWithoutTheBroker()
    {
        var ct = TestContext.Current.CancellationToken;
        var connection = Connect($"amqp://127.0.0.1:{ClosedPort()}/");
        var transport = Transport(connection, "unreachable");

        var result = await transport.CheckHealthAsync(ct);

        result.Status.Should().Be(HealthStatus.Unhealthy);
    }

    // The client recovers on its own after NetworkRecoveryInterval (5 s by default); the proxy keeps listening, so the recovery succeeds.
    [Fact]
    public async Task ConnectionLost_LogsItsTypeAndRecovers()
    {
        var ct = TestContext.Current.CancellationToken;
        var proxy = StartProxy();
        var logs = new FakeLogCollector();
        var connection = Connect(proxy.ConnectionString, logs);
        var transport = Transport(connection, "recovery");
        (await transport.CheckHealthAsync(ct)).Status.Should().Be(HealthStatus.Healthy);

        proxy.Cut();
        await Eventually.Async(() => Task.FromResult(logs.GetSnapshot().Should().Contain(record => record.Id.Id == 6002)), TimeSpan.FromSeconds(60), ct);

        var lost = logs.GetSnapshot().Should().Contain(record => record.Id.Id == 6001).Which;
        lost.Id.Name.Should().Be("BrokerConnectionLost");
        lost.Level.Should().Be(LogLevel.Warning);
        lost.GetStructuredStateValue("ReasonType").Should().NotBeNullOrEmpty();
        logs.GetSnapshot().Should().Contain(record => record.Id.Id == 6002).Which.Id.Name.Should().Be("BrokerConnectionRecovered");
        (await transport.CheckHealthAsync(ct)).Status.Should().Be(HealthStatus.Healthy);
        LogAssert.ContainsNo(logs, new Uri(broker.ConnectionString).UserInfo.Split(':')[1]);
    }

    // Disposes what the test opened, the last first.
    public async ValueTask DisposeAsync()
    {
        while (_owned.TryPop(out var owned))
        {
            await owned.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static RabbitMqTransport Transport(RabbitMqConnection connection, string service) =>
        new(connection, Options.Create(new MessagingOptions { App = "tests", Service = service, Transport = "RabbitMq" }));

    private RabbitMqConnection Connect(string connectionString, FakeLogCollector? logs = null)
    {
        var connection = new RabbitMqConnection(connectionString, new FakeLogger<RabbitMqConnection>(logs ?? new FakeLogCollector()));
        _owned.Push(connection);
        return connection;
    }

    private BrokerProxy StartProxy()
    {
        var proxy = new BrokerProxy(broker.ConnectionString);
        _owned.Push(proxy);
        return proxy;
    }

    // A port nothing listens on: taken from the system, then released.
    private static int ClosedPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    // Declaring an existing exchange with other properties fails with PRECONDITION_FAILED, so this passes only for a durable topic exchange.
    private async Task DeclareDurableTopicAsync(string exchange, CancellationToken ct)
    {
        var connection = await new ConnectionFactory { Uri = new Uri(broker.ConnectionString) }.CreateConnectionAsync(ct).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var channel = await connection.CreateChannelAsync(cancellationToken: ct).ConfigureAwait(false);
            await using (channel.ConfigureAwait(false))
            {
                await channel.ExchangeDeclareAsync(exchange, ExchangeType.Topic, durable: true, autoDelete: false, cancellationToken: ct)
                    .ConfigureAwait(false);
            }
        }
    }

    // Forwards connections to the broker and cuts them on demand: the client sees its connection fail, as on a network fault, and connects
    // again through the proxy, which keeps listening.
    private sealed class BrokerProxy : IAsyncDisposable
    {
        private readonly Uri _broker;
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Lock _gate = new();
        private readonly List<TcpClient> _open = [];
        private readonly Task _accepting;

        public BrokerProxy(string connectionString)
        {
            _broker = new Uri(connectionString);
            _listener.Start();
            _accepting = AcceptAsync(_stop.Token);
        }

        public string ConnectionString =>
            new UriBuilder(_broker) { Host = IPAddress.Loopback.ToString(), Port = ((IPEndPoint)_listener.LocalEndpoint).Port }.Uri.ToString();

        public void Cut()
        {
            lock (_gate)
            {
                _open.ForEach(client => client.Dispose());
                _open.Clear();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync().ConfigureAwait(false);
            _listener.Stop();
            Cut();
            await _accepting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _listener.Dispose();
            _stop.Dispose();
        }

        private static async Task PumpAsync(TcpClient from, TcpClient to, CancellationToken ct)
        {
            try
            {
                await from.GetStream().CopyToAsync(to.GetStream(), ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException)
            {
                // The other side closed, or Cut did.
            }
            finally
            {
                from.Dispose();
                to.Dispose();
            }
        }

        private async Task AcceptAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                var upstream = new TcpClient();
                lock (_gate)
                {
                    _open.Add(client);
                    _open.Add(upstream);
                }

                await upstream.ConnectAsync(_broker.Host, _broker.Port, ct).ConfigureAwait(false);
                _ = PumpAsync(client, upstream, ct);
                _ = PumpAsync(upstream, client, ct);
            }
        }
    }
}
