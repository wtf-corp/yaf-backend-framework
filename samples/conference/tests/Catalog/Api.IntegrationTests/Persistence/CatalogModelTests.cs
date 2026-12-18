using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using YAF.Persistence.EfCore.Jobs;
using YAF.Persistence.EfCore.Messaging;
using YAF.Persistence.EfCore.Workers;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// The catalog's model as dotnet ef builds it, through the design-time factory; building it opens no connection (05 §1–2).
public sealed class CatalogModelTests
{
    // The members of a speaker's memento with no column of their own: the encrypted ones are stored as …Protected (and …Hash when
    // searchable), and IsErased is not mapped (05 §6).
    private static readonly string[] s_protectedOrUnmapped =
        [nameof(Speaker.IMemento.Email), nameof(Speaker.IMemento.GivenName), nameof(Speaker.IMemento.IsErased)];

    [Fact]
    public void Sessions_MapsEveryMementoMember()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        var sessions = context.Model.FindEntityType(typeof(SessionData))!;

        sessions.GetTableName().Should().Be("sessions");
        sessions.GetProperties().Select(member => member.Name)
            .Concat(sessions.GetComplexProperties().Select(member => member.Name))
            .Concat(sessions.GetNavigations().Select(CollectionOf<Session.IMemento>))
            .Should().Contain(MembersOf<Session.IMemento>());
    }

    [Fact]
    public void Speakers_MapsEveryMementoMember()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        var speakers = context.Model.FindEntityType(typeof(SpeakerData))!;

        speakers.GetTableName().Should().Be("speakers");
        speakers.GetProperties().Select(member => member.Name)
            .Should().Contain(MembersOf<Speaker.IMemento>().Except(s_protectedOrUnmapped))
            .And.Contain(["EmailProtected", "EmailHash", "GivenNameProtected"])
            .And.NotContain(s_protectedOrUnmapped);
    }

    // A registration holds at most one seat of a session, which the store enforces too (plan 0033, "Idempotence").
    [Fact]
    public void Seats_MapsEveryMementoMemberWithOneSeatPerRegistration()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        var seats = context.Model.FindEntityType(typeof(SeatData))!;

        seats.GetTableName().Should().Be("seats");
        seats.GetProperties().Select(member => member.Name).Should().Contain(MembersOf<Seat.IMemento>());
        seats.GetIndexes().Should().ContainSingle(index => index.IsUnique)
            .Which.Properties.Select(member => member.Name).Should().Equal("SessionId", nameof(SeatData.RegistrationId));
    }

    // The context keeps the outbox that AddCatalogInfrastructure names in UseOutbox (06 §3, §6).
    [Fact]
    public void Model_HasTheOutbox()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        var outbox = context.Model.FindEntityType(typeof(OutboxRow));

        context.Should().BeAssignableTo<IOutboxDbContext>();
        outbox.Should().NotBeNull();
        outbox!.GetTableName().Should().Be("yaf_outbox");
    }

    // The context keeps the inbox that AddCatalogInfrastructure names in UseInbox, and the jobs, cron occurrences and leases of its background
    // work (06 §4; 07 §1, §3, §4); no process state, since Catalog has no process manager (plan 0033, Q4).
    [Fact]
    public void Model_HasTheInboxAndTheTablesOfBackgroundWork()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        var tables = context.Model.GetEntityTypes().Select(entity => entity.GetTableName()).ToList();

        context.Should().BeAssignableTo<IInboxDbContext>().And.BeAssignableTo<IJobsDbContext>().And.BeAssignableTo<ILeasesDbContext>();
        tables.Should().Contain(["yaf_inbox", "yaf_inbox_dead", "yaf_jobs", "yaf_cron_occurrences", "yaf_leases"])
            .And.NotContain("yaf_process_state");
    }

    // The migrations create the whole model (05 §9; samples/AGENTS.md rule 10).
    [Fact]
    public void Model_HasNoPendingChanges()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        context.Database.HasPendingModelChanges().Should().BeFalse();
    }

    [Fact]
    public void AllStrings_HaveAMaxLength()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        var strings = context.Model.GetEntityTypes().SelectMany(PropertiesOf).Where(StoredAsString).ToList();

        strings.Should().NotBeEmpty().And.OnlyContain(member => member.GetMaxLength() != null);
    }

    private static IEnumerable<string> MembersOf<TMemento>() =>
        typeof(TMemento).GetInterfaces().Prepend(typeof(TMemento)).SelectMany(contract => contract.GetProperties()).Select(member => member.Name);

    // The member of a memento that holds the collection a navigation maps: the one whose items the navigation's data class implements.
    private static string CollectionOf<TMemento>(INavigation navigation) =>
        typeof(TMemento).GetProperties()
            .Single(member => member.PropertyType.IsGenericType
                && member.PropertyType.GetGenericArguments()[0].IsAssignableFrom(navigation.TargetEntityType.ClrType))
            .Name;

    // The properties of a type and, recursively, of its complex properties' types.
    private static IEnumerable<IProperty> PropertiesOf(ITypeBase type) =>
        type.GetProperties().Concat(type.GetComplexProperties().SelectMany(member => PropertiesOf(member.ComplexType)));

    // A string column: a string member, or a typed member that a converter stores as a string.
    private static bool StoredAsString(IProperty member) =>
        (member.GetTypeMapping().Converter?.ProviderClrType ?? member.ClrType) == typeof(string);
}
