using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Configuration;
using YAF.Aspire.Hosting;

// The sample under Aspire (14 §1, in part; plan 0028, T27): one PostgreSQL server with a database per service, RabbitMQ, each service's
// migrator, and each API once its migrator has completed, on the RabbitMQ transport. Checked against Aspire.Hosting, .AppHost, .Dotnet
// and .PostgreSQL 17.0.1. No secret is in a committed file: the server's and the runtime roles' passwords are Aspire's generated parameters.
var builder = DistributedApplication.CreateBuilder(args);

var postgres = builder.AddPostgres("pg");
var rabbit = builder.AddYafRabbitMq("rabbit");

// Catalog's migrator composes the application layer, whose quiet hours are validated at start: the same keys as the API's appsettings.json.
AddService("catalog", "Catalog", ("QuietHours__Start", "22:00"), ("QuietHours__End", "07:00"), ("QuietHours__TimeZone", "Europe/Berlin"));
AddService("registrations", "Registrations");

builder.Build().Run();

// A service's database, its runtime role, its migrator and its API, named after the service's connection name; folder is its folder
// under Services; migratorSettings are further environment variables of the migrator. The migrator connects
// as the server's administrator and grants the runtime role (05 §9); the API connects as that role, which row-level security binds. The
// role is created when the container initialises its data directory, with a password generated for this run.
void AddService(string name, string folder, params (string Key, string Value)[] migratorSettings)
{
    var database = postgres.AddDatabase(name);
    var role = $"{name}_runtime";
    var password = builder.AddParameter($"{name}-runtime-password", new GenerateParameterDefault { MinLength = 24, Special = false }, secret: true);
    var passwordVariable = $"{name.ToUpperInvariant()}_RUNTIME_PASSWORD";

    // psql runs the init scripts; \getenv reads the password from the container's environment, and :'password' quotes it as a literal.
    postgres
        .WithEnvironment(passwordVariable, password)
        .WithContainerFiles("/docker-entrypoint-initdb.d", [new ContainerFile
        {
            Name = $"{role}.sql",
            Contents = $"""
                \getenv password {passwordVariable}
                CREATE ROLE {role} LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD :'password';
                """,
        }]);

    // The service's context reads this key in both hosts; the migrator only checks that it is set.
    var runtime = ReferenceExpression.Create(
        $"Host={postgres.Resource.Host};Port={postgres.Resource.Port};Username={role};Password={password};Database={name}");

    var migrator = builder.AddDotnetProject($"{name}-migrator", $"../Services/{folder}/Migrator/{folder}.Migrator.csproj")
        .WithReference(database, $"{name}-migrator")
        .WithEnvironment($"ConnectionStrings__{name}", runtime)
        .WithEnvironment($"Postgres__Roles__{name}__Runtime", role)
        .WithEnvironment("DOTNET_ENVIRONMENT", "Development")
        .WaitFor(database);
    foreach (var (key, value) in migratorSettings)
    {
        migrator.WithEnvironment(key, value);
    }

    var api = builder.AddDotnetProject($"{name}-api", $"../Services/{folder}/Api/{folder}.Api.csproj")
        .WithHttpEndpoint()
        .WithHttpHealthCheck("/health/ready")
        .WithEnvironment($"ConnectionStrings__{name}", runtime)
        .WithReference(rabbit)
        .WithEnvironment("Messaging__Transport", "RabbitMq")
        .WithEnvironment("DOTNET_ENVIRONMENT", "Development")
        .WaitFor(rabbit)
        .WaitForCompletion(migrator);

    // Until M13's development issuer (Q10 (a)): the dotnet user-jwts key and audiences, and the development grants, from the AppHost's own
    // configuration. The APIs run in Development, the only environment in which they trust that key.
    foreach (var section in (string[])["Authentication:Schemes:Bearer", "DevelopmentPrivileges"])
    {
        foreach (var entry in builder.Configuration.GetSection(section).AsEnumerable())
        {
            if (entry.Value is not null)
            {
                api.WithEnvironment(entry.Key.Replace(":", "__", StringComparison.Ordinal), entry.Value);
            }
        }
    }
}
