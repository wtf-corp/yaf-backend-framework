using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YAF.Application;
using YAF.Application.Configuration;

namespace Application.Tests.Configuration;

// 10 §1 rule 3; plan 0020, T6. Only the helper's reflection and the container create the fixtures below, which CA1812 does not see; the
// tests create them, which shows the analyzer that they are used.
public sealed class StartupChecksTests
{
    private const string BadValue = "not-a-number-0001";

    [Fact]
    public async Task Start_TwoInvalidSectionsAndAFailedCheck_FailsOnceListingAllThree()
    {
        var builder = NewBuilder(("Ports:Port", "0"), ("Names:Name", ""));
        builder.Services.AddYafOptions<PortOptions>("Ports");
        builder.Services.AddYafOptions<NameOptions>("Names");
        builder.Services.AddSingleton<IStartupCheck>(Failing());
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().SatisfyRespectively(
            failure => failure.Should().StartWith("Ports:Port"),
            failure => failure.Should().StartWith("Names:Name"),
            failure => failure.Should().Be("failing: The venue system is unreachable."));
    }

    [Fact]
    public async Task Start_AllPass_Starts()
    {
        var port = new PortOptions().Port + 1;
        var builder = NewBuilder(("Ports:Port", port.ToString(CultureInfo.InvariantCulture)));
        builder.Services.AddYafOptions<PortOptions>("Ports");
        builder.Services.AddSingleton<IStartupCheck>(Passing());
        using var host = builder.Build();

        await host.StartAsync(TestContext.Current.CancellationToken);

        host.Services.GetRequiredService<IOptions<PortOptions>>().Value.Port.Should().Be(port);
    }

    // The failure is the generated validator's own text, led by the section.
    [Fact]
    public async Task Start_OptionFailure_NamesSectionAndMember()
    {
        var expected = "Ports:" + new PortOptionsValidator().Validate(null, new PortOptions { Port = 0 }).Failures!.Single();
        var builder = NewBuilder(("Ports:Port", "0"));
        builder.Services.AddYafOptions<PortOptions>("Ports");
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().Equal(expected);
        expected.Should().StartWith("Ports:Port: ");
    }

    // Only AddYafApplication registers the runner here: no options go through the helper.
    [Fact]
    public async Task Start_CheckThrows_IsReportedAsAFailure()
    {
        var builder = NewBuilder();
        builder.Services.AddYafApplication(_ => { });
        builder.Services.AddSingleton<IStartupCheck>(new Check("throwing", () => throw new TimeoutException("The venue system did not answer.")));
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("throwing: ").And.Contain(nameof(TimeoutException));
    }

    [Fact]
    public async Task Start_EachFailureIsLoggedWithItsKey()
    {
        using var capture = new LogCapture();
        var builder = NewBuilder(("Ports:Port", "0"));
        builder.Logging.AddProvider(capture);
        builder.Services.AddYafOptions<PortOptions>("Ports");
        builder.Services.AddSingleton<IStartupCheck>(Failing());
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        await start.Should().ThrowAsync<OptionsValidationException>();
        capture.Records.Select(record => record.Key).Should().Equal("Ports", "Venue:Url");
    }

    // The binder's message quotes the value it could not convert; neither the log nor the failure may carry it (12 §2).
    [Fact]
    public async Task Start_ValueTheBinderCannotConvert_IsReportedWithItsSectionAndWithoutTheValue()
    {
        using var capture = new LogCapture();
        var builder = NewBuilder(("Ports:Port", BadValue));
        builder.Logging.AddProvider(capture);
        builder.Services.AddYafOptions<PortOptions>("Ports");
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().ContainSingle()
            .Which.Should().StartWith("Ports:Port: ").And.NotContain(BadValue);
        capture.Records.Should().ContainSingle().Which.Should().Match<(string? Key, string Text)>(record => record.Key == "Ports:Port" && !record.Text.Contains(BadValue));
    }

    // The key is found by converting each value of the section to the type of its member, nested objects included (owner's decision on #993).
    [Fact]
    public async Task Start_NestedValueTheBinderCannotConvert_NamesTheFullKeyWithoutTheValue()
    {
        using var capture = new LogCapture();
        var builder = NewBuilder(("Server:Name", "venue"), ("Server:Limits:Port", BadValue));
        builder.Logging.AddProvider(capture);
        builder.Services.AddYafOptions<ServerOptions>("Server");
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should()
            .Equal("Server:Limits:Port: the value does not convert to Int32.");
        capture.Records.Should().ContainSingle().Which.Should()
            .Match<(string? Key, string Text)>(record => record.Key == "Server:Limits:Port" && !record.Text.Contains(BadValue));
        new ServerOptionsValidator().Validate(null, new ServerOptions()).Succeeded.Should().BeTrue();
    }

    // The binder fails on an empty value for a member that cannot be empty; its key is named as well.
    [Fact]
    public async Task Start_EmptyValueTheBinderCannotConvert_NamesTheKey()
    {
        var builder = NewBuilder(("Ports:Port", ""));
        builder.Services.AddYafOptions<PortOptions>("Ports");
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should()
            .Equal("Ports:Port: the value does not convert to Int32.");
    }

    // A converter that throws an exception of its own, whose message quotes the value: the failure names the section only, without the value.
    [Fact]
    public async Task Start_ConverterThrowsAnUnusualException_NamesTheSectionWithoutTheValue()
    {
        using var capture = new LogCapture();
        var builder = NewBuilder(("Odd:Value", BadValue));
        builder.Logging.AddProvider(capture);
        builder.Services.AddYafOptions<OddOptions>("Odd");
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should()
            .Equal("Odd: a value of this section does not convert to the type of its member.");
        capture.Records.Should().ContainSingle().Which.Should().Match<(string? Key, string Text)>(record => record.Key == "Odd" && !record.Text.Contains(BadValue));
        new OddOptionsValidator().Validate(null, new OddOptions { Value = new OddValue() }).Succeeded.Should().BeTrue();
        new OddValueConverter().CanConvertFrom(typeof(string)).Should().BeTrue();
    }

    [Fact]
    public async Task Start_OneInvalidOption_ThrowsOneOptionsValidationExceptionWithOneFailure()
    {
        var builder = NewBuilder(("Ports:Port", "0"));
        builder.Services.AddYafOptions<PortOptions>("Ports");
        builder.Services.AddYafApplication(_ => { });
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Should()
            .Match<OptionsValidationException>(thrown => thrown.Failures.Count() == 1 && thrown.OptionsType == typeof(PortOptions));
    }

    [Fact]
    public async Task Start_PlainValidateOnStartAndAFailedCheck_ReportsBoth()
    {
        var builder = NewBuilder();
        builder.Services.AddOptions<NameOptions>("plain").Validate(static _ => false, "Plain is invalid.").ValidateOnStart();
        builder.Services.AddYafOptions<PortOptions>("Ports");
        builder.Services.AddSingleton<IStartupCheck>(Failing());
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<AggregateException>()).Which.InnerExceptions.OfType<OptionsValidationException>()
            .SelectMany(exception => exception.Failures).Should().BeEquivalentTo("Plain is invalid.", "failing: The venue system is unreachable.");
    }

    [Fact]
    public async Task Start_WithoutAddYafApplication_StillValidatesYafOptions()
    {
        var expected = "Names:" + new NameOptionsValidator().Validate(null, new NameOptions { Name = "" }).Failures!.Single();
        var builder = NewBuilder(("Names:Name", ""));
        builder.Services.AddYafOptions<NameOptions>("Names");
        using var host = builder.Build();

        var start = () => host.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowExactlyAsync<OptionsValidationException>()).Which.Failures.Should().Equal(expected);
    }

    private static HostApplicationBuilder NewBuilder(params (string Key, string Value)[] settings)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(settings.Select(setting => new KeyValuePair<string, string?>(setting.Key, setting.Value)));
        return builder;
    }

    private static Check Passing() => new("passing", StartupCheckResult.Ok);

    private static Check Failing() => new("failing", () => StartupCheckResult.Failed("The venue system is unreachable.", "Venue:Url"));

    private sealed class Check(string name, Func<StartupCheckResult> run) : IStartupCheck
    {
        public string Name => name;

        public ValueTask<StartupCheckResult> RunAsync(CancellationToken ct) => ValueTask.FromResult(run());
    }

    private sealed class LogCapture : ILoggerProvider
    {
        public List<(string? Key, string Text)> Records { get; } = [];

        public ILogger CreateLogger(string categoryName) => categoryName == "YAF.Application.Configuration.StartupChecks" ? new Logger(Records) : new Logger([]);

        public void Dispose() => Records.Clear();

        private sealed class Logger(List<(string? Key, string Text)> records) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                records.Add((
                    (state as IReadOnlyList<KeyValuePair<string, object?>>)?.FirstOrDefault(pair => pair.Key == "ConfigurationKey").Value as string,
                    formatter(state, exception) + exception));
        }
    }
}

internal sealed class PortOptions
{
    [Range(1, 65535)]
    public int Port { get; set; } = 8080;
}

[OptionsValidator]
internal sealed partial class PortOptionsValidator : IValidateOptions<PortOptions>;

internal sealed class NameOptions
{
    [Required(AllowEmptyStrings = false)]
    public string? Name { get; set; } = "venue";
}

[OptionsValidator]
internal sealed partial class NameOptionsValidator : IValidateOptions<NameOptions>;

internal sealed class ServerOptions
{
    [Required]
    public string? Name { get; set; } = "venue";

    [ValidateObjectMembers]
    public PortOptions Limits { get; set; } = new();
}

[OptionsValidator]
internal sealed partial class ServerOptionsValidator : IValidateOptions<ServerOptions>;

internal sealed class OddOptions
{
    [Required]
    public string? Name { get; set; } = "odd";

    public OddValue? Value { get; set; }
}

[OptionsValidator]
internal sealed partial class OddOptionsValidator : IValidateOptions<OddOptions>;

[TypeConverter(typeof(OddValueConverter))]
internal sealed class OddValue;

internal sealed class OddValueConverter : TypeConverter
{
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) => sourceType == typeof(string);

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) =>
        throw new KeyNotFoundException($"No odd value '{value}'.");
}
