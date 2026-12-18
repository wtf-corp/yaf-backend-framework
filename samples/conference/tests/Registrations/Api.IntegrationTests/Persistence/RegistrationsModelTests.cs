using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Persistence.EfCore.Design;
using YAF.Samples.Conference.Registrations.Domain.Attendees;
using YAF.Samples.Conference.Registrations.Infrastructure;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Registrations.Api.IntegrationTests.Persistence;

// The model of the Registrations context, built from the registrations of AddRegistrationsInfrastructure as dotnet ef builds it;
// building it opens no connection (05 §1–2, §6).
public sealed class RegistrationsModelTests : IDisposable
{
    // The members of an attendee's memento with no column of their own: the encrypted ones are stored as …Protected (and …Hash when
    // searchable), and IsErased is not mapped (05 §6).
    private static readonly string[] s_protectedOrUnmapped =
    [
        nameof(Attendee.IMemento.Email),
        nameof(Attendee.IMemento.GivenName),
        nameof(Attendee.IMemento.DietaryNote),
        nameof(Attendee.IMemento.IsErased),
    ];

    private readonly ServiceProvider _services = BuildServices();

    [Fact]
    public void Model_MapsAttendeesWithProtectedEmailHashAndClearFamilyName()
    {
        var context = _services.GetRequiredService<RegistrationsDbContext>();

        var attendees = context.Model.FindEntityType(typeof(AttendeeData))!;

        attendees.GetTableName().Should().Be("attendees");
        attendees.GetProperties().Select(member => member.Name)
            .Should().Contain(MembersOf<Attendee.IMemento>().Except(s_protectedOrUnmapped))
            .And.Contain(["EmailProtected", "EmailHash", "GivenNameProtected", "DietaryNoteProtected"])
            .And.NotContain(s_protectedOrUnmapped);
        attendees.FindProperty(nameof(Attendee.IMemento.FamilyName))!.GetMaxLength().Should().Be(100);
    }

    [Fact]
    public void Model_HasSubjectKeysAndTheAuditTables()
    {
        var context = _services.GetRequiredService<RegistrationsDbContext>();

        var tables = context.Model.GetEntityTypes().Select(type => type.GetTableName());

        tables.Should().Contain(["yaf_subject_keys", "yaf_audit", "yaf_audit_seals", "yaf_audit_checkpoints", "yaf_audit_anchor"]);
    }

    // The fan-out after a cancelled session lists a tenant's open registrations of one session through the index (16 §3).
    [Fact]
    public void Model_MapsRegistrationsWithTheIndexOfTheFanOut()
    {
        var context = _services.GetRequiredService<RegistrationsDbContext>();

        var registrations = context.Model.FindEntityType(typeof(RegistrationData))!;

        registrations.GetTableName().Should().Be("registrations");
        registrations.GetIndexes().Select(index => string.Join(", ", index.Properties.Select(member => ((IProperty)member).GetColumnName())))
            .Should().Contain("tenant_id, session_id, status");
    }

    // The tables of the outbox, the jobs and cron, the process state, the leases and the business events (05 §2; 06 §3; 07 §1, §4; 04 §9).
    [Fact]
    public void Model_HasTheTablesOfTheBackgroundWork()
    {
        var context = _services.GetRequiredService<RegistrationsDbContext>();

        var tables = context.Model.GetEntityTypes().Select(type => type.GetTableName());

        tables.Should().Contain(["yaf_outbox", "yaf_jobs", "yaf_cron_occurrences", "yaf_process_state", "yaf_leases", "yaf_business_events"]);
    }

    // The migrations create what the model holds (samples/AGENTS.md rule 10).
    [Fact]
    public void Model_HasNoPendingChanges()
    {
        var context = _services.GetRequiredService<RegistrationsDbContext>();

        context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    [Fact]
    public void EveryString_HasAMaxLength()
    {
        var context = _services.GetRequiredService<RegistrationsDbContext>();

        var strings = context.Model.GetEntityTypes().SelectMany(PropertiesOf).Where(StoredAsString).ToList();

        strings.Should().NotBeEmpty().And.OnlyContain(member => member.GetMaxLength() != null);
    }

    public void Dispose() => _services.Dispose();

    // The services dotnet ef builds the context from: the module's registrations, over a connection string that is never opened.
    private static ServiceProvider BuildServices()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:registrations", "Host=localhost;Database=registrations")]);
        builder.Services.AddYafDesignTimeContext();
        builder.AddRegistrationsInfrastructure();
        return builder.Services.BuildServiceProvider();
    }

    private static IEnumerable<string> MembersOf<TMemento>() =>
        typeof(TMemento).GetInterfaces().Prepend(typeof(TMemento)).SelectMany(contract => contract.GetProperties()).Select(member => member.Name);

    // The properties of a type and, recursively, of its complex properties' types.
    private static IEnumerable<IProperty> PropertiesOf(ITypeBase type) =>
        type.GetProperties().Concat(type.GetComplexProperties().SelectMany(member => PropertiesOf(member.ComplexType)));

    // A string column: a string member, or a typed member that a converter stores as a string.
    private static bool StoredAsString(IProperty member) =>
        (member.GetTypeMapping().Converter?.ProviderClrType ?? member.ClrType) == typeof(string);
}
