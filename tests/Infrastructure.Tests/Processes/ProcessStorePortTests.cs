using YAF.Infrastructure.Processes;

namespace Infrastructure.Tests.Processes;

// 04 §9; plan 0032, T32, "Process managers". A stored process keeps its columns, the router changes its data and status only, and neither
// its data nor its key reaches a text made of it.
public sealed class ProcessStorePortTests
{
    private const string Type = "process:Registrations.RegistrationProcess";
    private const string Key = "0193c1a2-7d4e-7000-8000-000000000001";
    private const string Data = """{"step":"awaiting-seat"}""";

    [Fact]
    public void StoredProcess_KeepsTypeKeyDataStatusAndVersion()
    {
        var process = new StoredProcess(Type, Key, Data, StoredProcess.Active, Version: 3);

        process.Type.Should().Be(Type);
        process.Key.Should().Be(Key);
        process.Data.Should().Be(Data);
        process.Status.Should().Be("active");
        process.Version.Should().Be(3);
    }

    [Fact]
    public void With_NewDataAndStatus_KeepsTypeKeyAndVersion()
    {
        var process = new StoredProcess(Type, Key, "{}", StoredProcess.Active, Version: 3);

        var ended = process with { Data = Data, Status = StoredProcess.Completed };

        ended.Should().Be(new StoredProcess(Type, Key, Data, "completed", Version: 3));
    }

    [Theory]
    [InlineData("", Key, Data, "active", 0)]
    [InlineData(Type, "", Data, "active", 0)]
    [InlineData(Type, Key, "", "active", 0)]
    [InlineData(Type, Key, Data, "Active", 0)]
    [InlineData(Type, Key, Data, "active", -1)]
    public void StoredProcess_RequiresATypeAKeyDataAKnownStatusAndAVersion(string type, string key, string data, string status, int version)
    {
        var create = () => new StoredProcess(type, key, data, status, version);

        create.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData(Data, "paused")]
    [InlineData("", StoredProcess.Active)]
    public void With_EmptyDataOrAnUnknownStatus_Throws(string data, string status)
    {
        var process = new StoredProcess(Type, Key, Data, StoredProcess.Active, Version: 0);

        var change = () => process with { Data = data, Status = status };

        change.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ToString_IsTheType()
    {
        var process = new StoredProcess(Type, Key, Data, StoredProcess.Active, Version: 0);

        process.ToString().Should().Be(Type);
    }
}
