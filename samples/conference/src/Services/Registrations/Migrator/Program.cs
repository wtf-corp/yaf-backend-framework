using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Persistence.EfCore.Migrator;
using YAF.Samples.Conference.Registrations.Application;
using YAF.Samples.Conference.Registrations.Infrastructure;
using YAF.Samples.Conference.Registrations.Infrastructure.Persistence;

// The Registrations service's migrator (05 §9): it migrates the service's database with ConnectionStrings:registrations-migrator, grants
// the role named by Postgres:Roles:registrations:Runtime, checks the database's isolation, and exits with 0, or non-zero on failure. The
// API never migrates.
var builder = Host.CreateApplicationBuilder(args);
builder.AddRegistrationsApplication();
builder.AddRegistrationsInfrastructure();
builder.Services.AddHostedService<MigratorWorker<RegistrationsDbContext>>();

builder.Build().Run();
