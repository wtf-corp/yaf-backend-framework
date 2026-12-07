using System.Reflection;
using Microsoft.Extensions.Options;
using YAF.Compliance;
using YAF.Core.Classification;
using YAF.Testing;

namespace Compliance.Tests;

// 10 §2, §5 item 3; ADR-0021 decision 5; plan 0020, T50, deviation 1.
public sealed class ConfigurationReferenceTests
{
    [Fact]
    public void CommittedFile_MatchesTheOptions()
    {
        var root = YafCompliance.FindRoot(AppContext.BaseDirectory);

        var committed = File.ReadAllText(Path.Combine(root, ConfigurationReference.Path));

        committed.Should().Be(ConfigurationReference.Render(), "the committed file is regenerated with `dotnet run --project tools/Compliance -- generate`");
    }

    [Fact]
    public void Keys_MatchApproved()
    {
        var actual = string.Join('\n', ConfigurationReference.ApprovedLines());

        // A new, changed or removed configuration key is a reviewed change of configuration.approved.txt.
        Approvals.Verify(actual, "configuration");
    }

    [Fact]
    public void SecretMember_ShowsNoDefault()
    {
        var defaults = new SecretDefaultOptions();

        var key = ConfigurationReference.Keys("Test", defaults, reloadable: false).Single(entry => entry.Key == "Test:ApiKey");

        key.Secret.Should().BeTrue();
        key.Default.Should().Be("-");
    }

    [Fact]
    public void Keys_DictionaryOfScalarsAndOfDictionaries_ListsEntryNamesAndKeepsTheSecretFlag()
    {
        var defaults = new RingOptions();

        var keys = ConfigurationReference.Keys("Test", defaults, reloadable: false);

        keys.Select(key => $"{key.Key} | {key.Type} | {key.Default} | {key.Secret}").Should().Equal(
            "Test:Current:<name> | string | - | False",
            "Test:Keys:<name>:<name> | string | - | True");
    }

    [Fact]
    public void EveryRegisteredSection_IsInTheFile()
    {
        var root = YafCompliance.FindRoot(AppContext.BaseDirectory);

        var committed = File.ReadAllText(Path.Combine(root, ConfigurationReference.Path));

        ReferenceHost.Sections().Should().AllSatisfy(section => committed.Should().Contain($"## `{section.Section}`"));
    }

    [Fact]
    public void ReferenceHost_RegistersEveryValidatedOptionsClass()
    {
        var registered = ReferenceHost.Sections().Select(section => section.OptionsType).ToHashSet();

        var validated = ReferenceHost.Assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsDefined(typeof(OptionsValidatorAttribute), inherit: false))
            .SelectMany(type => type.GetInterfaces())
            .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IValidateOptions<>))
            .Select(type => type.GetGenericArguments()[0]);

        validated.Should().BeSubsetOf(registered, "every options class a package validates is registered by an Add* the reference host calls");
    }

    [Fact]
    public void Render_ListsTheKeysOfEveryPackage()
    {
        var reference = ConfigurationReference.Render();

        reference.Should().StartWith(ConfigurationReference.GeneratedNotice);
        reference.Should().ContainAll(
            "`Yaf:Pipeline:DefaultTimeout`",
            "`Security:AcknowledgedUnsafe`",
            "`Authorization:PrivilegeCache:Lifetime`",
            "`Auth:StepUp:RequiredAmr`",
            "`Auth:Jwt:Claims:Subject`",
            "`Auth:Jwt:Providers:<name>:Authority`",
            "`TenantResolution:Header`",
            "`Http:ValidationStatusCode`",
            "`Http:ProblemDetails:TypeBaseUri`",
            "`Redaction:Hmac:KeyId`",
            "`Redaction:Hmac:Key`",
            "`Telemetry:Sampling:Enabled`",
            "`Telemetry:LogBuffering:Enabled`",
            "`Paging:MaxLimit`",
            "`Persistence:DisableRowLevelSecurity`");
    }

    [Fact]
    public void Render_TakesTheDescriptionFromTheXmlDocs()
    {
        var reference = ConfigurationReference.Render();

        reference.Should().Contain("| `Paging:MaxLimit` | int | `200` | no | no | no | Gets or sets the largest number of rows one page returns (key `Paging:MaxLimit`).");
    }

    private sealed class RingOptions
    {
        [SecretData]
        public IDictionary<string, IDictionary<string, string>> Keys { get; } = new Dictionary<string, IDictionary<string, string>>(StringComparer.Ordinal);

        public IDictionary<string, string> Current { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private sealed class SecretDefaultOptions
    {
        [SecretData]
        public string? ApiKey { get; set; } = "placeholder-not-a-secret";
    }
}
