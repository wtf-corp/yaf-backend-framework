using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using YAF.Application.Context;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.Paging;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Paging;

// ToCursorListAsync on PostgreSQL (05 §3): a sorted list is read page by page through the opaque cursor of the page before, with a keyset
// predicate instead of an offset, ties broken by id and null sort values last. The rows are the course rows of the test model, read under
// the tenant filter; each test stores its courses in a database of its own, and another tenant's course beside them.
[Trait("Category", "Docker")]
public sealed class CursorPagingTests(YafPostgreSqlFixture postgres) : IClassFixture<YafPostgreSqlFixture>
{
    private static readonly SortMap<CourseData> s_map = new SortMap<CourseData>(x => x.Id)
        .Add("title", x => x.Title)
        .Add("capacity", x => x.Capacity)
        .Add("waitlist", x => x.Waitlist);

    private static readonly PagingOptions s_paging = new();
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly TenantId _tenant = TenantId.New();

    [Fact]
    public async Task Pages_CoverTheListOnceInOrder()
    {
        var rows = Enumerable.Range(1, 7).Select(i => Row($"Course {i:D2}")).Reverse().ToArray();
        using var services = await SeedAsync(rows);

        var pages = await ReadAllAsync(services, "title", 3);

        pages.Select(page => page.Count).Should().Equal(3, 3, 1);
        pages.SelectMany(page => page).Should().Equal(rows.OrderBy(row => row.Title, StringComparer.Ordinal).Select(row => row.Id));
    }

    [Fact]
    public async Task TiesOnTheSortValue_AreBrokenById()
    {
        var rows = Enumerable.Range(0, 5).Select(_ => Row("Course", capacity: 10)).ToArray();
        using var services = await SeedAsync(rows);

        var pages = await ReadAllAsync(services, "capacity", 2);

        pages.SelectMany(page => page).Should().Equal(ById(rows));
    }

    [Theory]
    [InlineData("-title")]
    [InlineData("-capacity,title")]
    [InlineData("capacity,-title")]
    public async Task Descending_And_Mixed_Sorts(string sort)
    {
        ArgumentNullException.ThrowIfNull(sort);
        Seeded[] rows =
        [
            Row("A", capacity: 2), Row("B", capacity: 1), Row("C", capacity: 2), Row("D", capacity: 1), Row("E", capacity: 3),
            Row("E", capacity: 3), Row("F", capacity: 2),
        ];
        using var services = await SeedAsync(rows);

        var pages = await ReadAllAsync(services, sort, 2);

        pages.SelectMany(page => page).Should().Equal(Expected(rows, sort));
    }

    [Fact]
    public async Task TheLastPage_HasNoCursor()
    {
        var rows = Enumerable.Range(1, 4).Select(i => Row($"Course {i}")).ToArray();
        using var services = await SeedAsync(rows);

        var first = await ListAsync(services, "title", new Cursor(null, 2));
        var last = await ListAsync(services, "title", new Cursor(first.NextCursor, 2));
        var whole = await ListAsync(services, "title", new Cursor(null, 4));

        first.HasMore.Should().BeTrue();
        last.Items.Should().HaveCount(2);
        last.HasMore.Should().BeFalse();
        last.NextCursor.Should().BeNull();
        whole.Items.Should().HaveCount(4);
        whole.HasMore.Should().BeFalse();
        whole.NextCursor.Should().BeNull();
    }

    // One row past the page is read to learn whether more follow; that fetch size must not overflow at the largest limit.
    [Fact]
    public async Task ToCursorListAsync_LimitIntMaxValue_ReturnsEveryRow()
    {
        using var services = await SeedAsync([Row("A"), Row("B"), Row("C")]);
        var paging = new PagingOptions { MaxLimit = int.MaxValue };

        var page = await ListAsync(services, "title", new Cursor(null, int.MaxValue), paging: paging);

        page.Items.Select(row => row.Title).Should().Equal("A", "B", "C");
        page.HasMore.Should().BeFalse();
        page.NextCursor.Should().BeNull();
    }

    [Theory]
    [InlineData("waitlist")]
    [InlineData("-waitlist")]
    public async Task NullSortValues_SortLast(string sort)
    {
        ArgumentNullException.ThrowIfNull(sort);
        Seeded[] rows = [Row("A", waitlist: 3), Row("B"), Row("C", waitlist: 1), Row("D"), Row("E", waitlist: 2), Row("F")];
        using var services = await SeedAsync(rows);

        var pages = await ReadAllAsync(services, sort, 2);

        pages.SelectMany(page => page).Should().Equal(Expected(rows, sort));
        pages.SelectMany(page => page).TakeLast(3).Should().BeEquivalentTo(rows.Where(row => row.Waitlist is null).Select(row => row.Id));
    }

    [Fact]
    public async Task TheQuery_IsOneStatementWithAKeysetPredicate()
    {
        using var services = await SeedAsync([Row("A"), Row("B"), Row("C")]);
        var first = await ListAsync(services, "-title", new Cursor(null, 1));
        var statements = new CourseStatements();

        var second = await ListAsync(services, "-title", new Cursor(first.NextCursor, 1), statements);

        second.Items.Should().ContainSingle().Which.Title.Should().Be("B");
        var statement = statements.Texts.Should().ContainSingle().Which;
        statement.Should().MatchRegex(@"c\.title < @\w+ OR \(c\.title = @\w+ AND c\.id > @\w+\)").And.Contain("LIMIT").And.NotContain("OFFSET");
    }

    private static Seeded Row(string title, int capacity = 0, int? waitlist = null) => new(Guid.CreateVersion7(), title, capacity, waitlist);

    private static IEnumerable<Guid> ById(IEnumerable<Seeded> rows) => rows.Select(row => row.Id).OrderBy(id => id.ToString(), StringComparer.Ordinal);

    // The order PostgreSQL gives the sort: titles here compare the same in its collation as ordinally, a uuid compares as its hex text, and
    // a null sort value comes after every value in both directions.
    private static IEnumerable<Guid> Expected(Seeded[] rows, string sort)
    {
        var ordered = rows.OrderBy(_ => 0);
        foreach (var field in sort.Split(','))
        {
            var descending = field[0] == '-';
            switch (descending ? field[1..] : field)
            {
                case "title":
                    ordered = descending
                        ? ordered.ThenByDescending(row => row.Title, StringComparer.Ordinal)
                        : ordered.ThenBy(row => row.Title, StringComparer.Ordinal);
                    break;
                case "capacity":
                    ordered = descending ? ordered.ThenByDescending(row => row.Capacity) : ordered.ThenBy(row => row.Capacity);
                    break;
                default:
                    ordered = ordered.ThenBy(row => row.Waitlist is null);
                    ordered = descending ? ordered.ThenByDescending(row => row.Waitlist) : ordered.ThenBy(row => row.Waitlist);
                    break;
            }
        }

        return ordered.ThenBy(row => row.Id.ToString(), StringComparer.Ordinal).Select(row => row.Id);
    }

    // Reads the list from the first page until a page has no cursor, and returns the ids of each page.
    private static async Task<List<List<Guid>>> ReadAllAsync(ServiceProvider services, string sort, int limit)
    {
        var pages = new List<List<Guid>>();
        string? after = null;
        do
        {
            var page = await ListAsync(services, sort, new Cursor(after, limit)).ConfigureAwait(true);
            pages.Add([.. page.Items.Select(row => row.Id)]);
            after = page.NextCursor;
        }
        while (after is not null && pages.Count < 20);

        return pages;
    }

    private static async Task<PagedList<CourseData>> ListAsync(
        ServiceProvider services, string sort, Cursor cursor, CourseStatements? statements = null, PagingOptions? paging = null)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        if (statements is not null)
        {
            context = new CourseContext(
                new DbContextOptionsBuilder<CourseContext>(scope.ServiceProvider.GetRequiredService<DbContextOptions<CourseContext>>())
                    .AddInterceptors(statements).Options,
                scope.ServiceProvider.GetRequiredService<YAF.Persistence.EfCore.IYafDbContextServices>());
        }

        await using var dispose = context.ConfigureAwait(true);
        return await context.Courses.AsNoTracking()
            .ToCursorListAsync(s_map, sort, cursor, paging ?? s_paging, TestContext.Current.CancellationToken)
            .ConfigureAwait(true);
    }

    // Creates a database, stores another tenant's course and then the given ones in this test's tenant; returns the services of an app
    // on it in this test's tenant.
    private async Task<ServiceProvider> SeedAsync(Seeded[] rows)
    {
        var database = await MigratedDatabase.CreateAsync(postgres, $"cursor_{Guid.CreateVersion7():N}", _ct).ConfigureAwait(true);
        using var other = Services(database, TenantId.New());
        await StoreAsync(other, [Row("Course 00")]).ConfigureAwait(true);

        var services = Services(database, _tenant);
        await StoreAsync(services, rows).ConfigureAwait(true);
        return services;
    }

    private async Task StoreAsync(ServiceProvider services, Seeded[] rows)
    {
        using var scope = services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CourseContext>();
        context.AddRange(rows.Select(row =>
        {
            var data = new CourseData();
            Course.Create(CourseId.From(row.Id), row.Title).Snapshot(data);
            data.Capacity = row.Capacity;
            data.Waitlist = row.Waitlist;
            return data;
        }));
        await context.SaveChangesAsync(_ct).ConfigureAwait(true);
    }

    private static ServiceProvider Services(YafTestDatabase database, TenantId tenant)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(
            [KeyValuePair.Create<string, string?>("ConnectionStrings:courses", database.RuntimeConnectionString)]);
        builder.Services.AddSingleton<IExecutionContextAccessor>(FakeExecutionContext.ForUser(UserId.New(), tenant));
        builder.Services.AddSingleton(new TestClock().TimeProvider);
        TestKeys.AddTo(builder);
        builder.AddYafPostgres<CourseContext>("courses");
        return builder.Services.BuildServiceProvider();
    }

    private sealed record Seeded(Guid Id, string Title, int Capacity, int? Waitlist);

    // Keeps the text of each statement that reads the courses table.
    private sealed class CourseStatements : DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("courses", StringComparison.OrdinalIgnoreCase))
            {
                Texts.Add(command.CommandText);
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
