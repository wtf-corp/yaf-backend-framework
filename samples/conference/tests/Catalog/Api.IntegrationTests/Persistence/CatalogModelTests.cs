using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using YAF.Samples.Conference.Catalog.Domain.Sessions;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence.DataModel;

namespace YAF.Samples.Conference.Catalog.Api.IntegrationTests.Persistence;

// The catalog's model as dotnet ef builds it, through the design-time factory; building it opens no connection (05 §1–2).
public sealed class CatalogModelTests
{
    [Fact]
    public void Sessions_MapsEveryMementoMember()
    {
        using var context = new CatalogDbContextFactory().CreateDbContext([]);

        var sessions = context.Model.FindEntityType(typeof(SessionData))!;

        sessions.GetTableName().Should().Be("sessions");
        sessions.GetProperties().Select(member => member.Name)
            .Concat(sessions.GetComplexProperties().Select(member => member.Name))
            .Should().Contain(MembersOf<Session.IMemento>());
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

    // The properties of a type and, recursively, of its complex properties' types.
    private static IEnumerable<IProperty> PropertiesOf(ITypeBase type) =>
        type.GetProperties().Concat(type.GetComplexProperties().SelectMany(member => PropertiesOf(member.ComplexType)));

    // A string column: a string member, or a typed member that a converter stores as a string.
    private static bool StoredAsString(IProperty member) =>
        (member.GetTypeMapping().Converter?.ProviderClrType ?? member.ClrType) == typeof(string);
}
