using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using YAF.Persistence.EfCore.Migrator;
using YAF.Samples.Conference.Catalog.Application;
using YAF.Samples.Conference.Catalog.Infrastructure;
using YAF.Samples.Conference.Catalog.Infrastructure.Persistence;

// The Catalog service's migrator (05 §9): it migrates the catalog's database with ConnectionStrings:catalog-migrator, grants the role named
// by Postgres:Roles:catalog:Runtime, checks the database's isolation, and exits with 0, or non-zero on failure. The API never migrates.
var builder = Host.CreateApplicationBuilder(args);
builder.AddCatalogApplication();
builder.AddCatalogInfrastructure();
builder.Services.AddHostedService<MigratorWorker<CatalogDbContext>>();

builder.Build().Run();
