using YAF.Testing.Integration;

namespace YAF.Samples.Conference.Messaging.IntegrationTests;

// The transport both services run on in these tests, from the environment variable CONFERENCE_TEST_TRANSPORT (06 §8 item 6; plan 0028,
// T21): InMemory, the default, or RabbitMq, on the broker of YafRabbitMqFixture. The CI job runs the tests once per value (T22). Only the
// settings differ; the services' code is the same in both runs.
internal static class ConferenceBroker
{
    public const string Variable = "CONFERENCE_TEST_TRANSPORT";

    // An unknown value fails every test that reads it, naming the variable, rather than running on a transport nobody asked for.
    public static bool IsInMemory => Environment.GetEnvironmentVariable(Variable) switch
    {
        null or "" or "InMemory" => true,
        "RabbitMq" => false,
        var other => throw new InvalidOperationException($"{Variable} is '{other}'; use InMemory or RabbitMq."),
    };

    // The messaging settings each service's host gets: its transport, with the broker's connection on RabbitMq; the topology is provisioned
    // (06 §6), as by default.
    public static IReadOnlyList<KeyValuePair<string, string?>> MessagingConfiguration(YafRabbitMqFixture rabbit) => IsInMemory
        ? [KeyValuePair.Create<string, string?>("Messaging:Transport", "InMemory"), KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision")]
        : [
            KeyValuePair.Create<string, string?>("Messaging:Transport", "RabbitMq"),
            KeyValuePair.Create<string, string?>("Messaging:Topology", "Provision"),
            KeyValuePair.Create<string, string?>("ConnectionStrings:rabbit", rabbit.ConnectionString),
        ];
}
