using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Persistence.EfCore.PostgreSql.Tests.Fixtures;
using Persistence.EfCore.PostgreSql.Tests.Repositories;
using YAF.Application;
using YAF.Application.Context;
using YAF.Application.Security;
using YAF.Core.Ids;
using YAF.Persistence.EfCore.PostgreSql;
using YAF.Testing;
using YAF.Testing.Integration;

namespace Persistence.EfCore.PostgreSql.Tests.Tenancy;

// A database of the fixture model, set up by the migrator, which grants the runtime role (plan 0018, T34, T75), and the scopes the store
// isolation tests run in as the runtime role (05 §11; plan 0018, T35). Each scope registers the course context as an app does, for the
// execution context the test gives, and keeps the security events recorded in it.
internal sealed class IsolationHost
{
    private IsolationHost(string connectionString) => ConnectionString = connectionString;

    // The runtime role's connection string.
    public string ConnectionString { get; }

    public static async Task<IsolationHost> CreateAsync(YafPostgreSqlFixture postgres, CancellationToken ct) => new(
        (await MigratedDatabase.CreateAsync(postgres, $"isolation_{Guid.CreateVersion7():N}", ct).ConfigureAwait(true)).RuntimeConnectionString);

    public Scope Open(TenantId tenant) => Open(FakeExecutionContext.ForUser(UserId.New(), tenant));

    // A scope on the runtime role's connection string, or on the one given.
    public Scope Open(FakeExecutionContext context, string? connectionString = null) => new(connectionString ?? ConnectionString, context);

    // Stores the courses with the title for the tenant as the runtime role, through the repository and one save, as a command does; returns
    // the id of the first.
    public async Task<CourseId> SeedAsync(TenantId tenant, string title, CancellationToken ct, int count = 1)
    {
        var first = CourseId.New();
        using var scope = new CourseScope(ConnectionString, tenant);
        foreach (var id in Enumerable.Range(1, count - 1).Select(_ => CourseId.New()).Prepend(first))
        {
            await scope.Repository.AddAsync(Course.Create(id, title), ct).ConfigureAwait(true);
        }

        await scope.Context.SaveChangesAsync(ct).ConfigureAwait(true);
        return first;
    }

    // Starts counting the commands Npgsql sends to this database, the ones that pass EF Core's interceptors by and the ones it sees.
    public CommandCounter CountCommands() => new(new NpgsqlConnectionStringBuilder(ConnectionString).Database!);

    // Opens the policy for the rest of the context's transaction: bypass on, as if the settings were wrong.
    public static Task<List<string>> OpenThePolicyAsync(DbContext context, CancellationToken ct)
        => RawAsync(context, command => command.CommandText = "SELECT set_config('yaf.bypass_rls', 'on', true)", ct);

    public static Task<List<string>> CountCoursesAsync(DbContext context, CancellationToken ct)
        => RawAsync(context, command => command.CommandText = "SELECT count(*) FROM courses", ct);

    // The plan of a query of every course, with the rows and loops of each node as the query ran.
    public static Task<List<string>> ExplainCoursesAsync(DbContext context, CancellationToken ct) => RawAsync(
        context, command => command.CommandText = "EXPLAIN (ANALYZE, COSTS OFF, TIMING OFF, SUMMARY OFF) SELECT id FROM courses", ct);

    // Runs the command on the context's connection, in its transaction if it has one, past EF Core and so past its interceptors; returns
    // the first column of each row as text.
    private static async Task<List<string>> RawAsync(DbContext context, Action<DbCommand> text, CancellationToken ct)
    {
        await context.Database.OpenConnectionAsync(ct).ConfigureAwait(true);
        var command = context.Database.GetDbConnection().CreateCommand();
        await using (command.ConfigureAwait(true))
        {
            text(command);
            command.Transaction = context.Database.CurrentTransaction?.GetDbTransaction();
            var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(true);
            await using (reader.ConfigureAwait(true))
            {
                List<string> rows = [];
                while (await reader.ReadAsync(ct).ConfigureAwait(true))
                {
                    rows.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
                }

                return rows;
            }
        }
    }

    // Also the scope's security event recorder, which keeps what is recorded.
    internal sealed class Scope : IDisposable, ISecurityEventRecorder
    {
        private readonly ServiceProvider _services;
        private readonly IServiceScope _scope;
        private readonly ConcurrentQueue<SecurityEvent> _events = new();

        public Scope(string connectionString, FakeExecutionContext context)
        {
            var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
            builder.Configuration.AddInMemoryCollection([KeyValuePair.Create<string, string?>("ConnectionStrings:courses", connectionString)]);
            builder.Services.AddSingleton<IExecutionContextAccessor>(context);
            builder.Services.AddSingleton(new TestClock().TimeProvider);
            builder.Services.AddSingleton<ISecurityEventRecorder>(this);
            builder.Services.AddYafApplication(_ => { });
            TestKeys.AddTo(builder);
            builder.AddYafPostgres<CourseContext>("courses");
            _services = builder.Services.BuildServiceProvider();
            _scope = _services.CreateScope();
            Context = Get<CourseContext>();
        }

        public CourseContext Context { get; }

        public IReadOnlyList<SecurityEvent> Events => [.. _events];

        public void Record(SecurityEvent securityEvent) => _events.Enqueue(securityEvent);

        public T Get<T>()
            where T : notnull
            => _scope.ServiceProvider.GetRequiredService<T>();

        public void Dispose()
        {
            _scope.Dispose();
            _services.Dispose();
        }
    }

    // The query text of each command Npgsql sends to the database while it is not disposed.
    internal sealed class CommandCounter : IDisposable
    {
        private readonly ConcurrentQueue<string> _commands = new();
        private readonly ActivityListener _listener;

        public CommandCounter(string database)
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Npgsql",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = activity =>
                {
                    if (activity.GetTagItem("db.namespace") as string == database && activity.GetTagItem("db.query.text") is string text)
                    {
                        _commands.Enqueue(text);
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public IReadOnlyList<string> Commands => [.. _commands];

        public void Dispose() => _listener.Dispose();
    }
}
