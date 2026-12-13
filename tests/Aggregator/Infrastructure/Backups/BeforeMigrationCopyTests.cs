using ContainerForest.Aggregator.Application.Live;
using ContainerForest.Aggregator.Infrastructure.Accounts;
using ContainerForest.Aggregator.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Backups;

public sealed class BeforeMigrationCopyTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("cf-migration-test-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string DatabasePath => Path.Combine(directory, "aggregator.db");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public async Task A_new_database_gets_no_copy()
    {
        await using var services = BuildServices();

        await new DatabaseMigrator(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<DatabaseMigrator>.Instance).StartAsync(Ct);

        Assert.False(File.Exists(DatabasePath + DatabaseMigrator.BeforeMigrationSuffix));
    }

    [Fact]
    public async Task An_existing_database_is_copied_before_a_migration()
    {
        await using var services = BuildServices();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AggregatorDbContext>();
            var migrations = db.Database.GetMigrations().ToList();
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(migrations[^2], cancellationToken: Ct);
        }

        await new DatabaseMigrator(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<DatabaseMigrator>.Instance).StartAsync(Ct);

        Assert.True(File.Exists(DatabasePath + DatabaseMigrator.BeforeMigrationSuffix));
    }

    [Fact]
    public async Task Existing_environments_get_slugs_from_their_names()
    {
        await using var services = BuildServices();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AggregatorDbContext>();
            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith("_EnvironmentSlugsAndDeploymentNumbers", StringComparison.Ordinal)) - 1];
            await db.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
            foreach (var (name, createdAt) in new[] { ("Prod EU", 1L), ("prod/eu", 2L), ("L1", 3L) })
            {
                await db.Database.ExecuteSqlAsync(
                    $"INSERT INTO Environments (Id, Name, IsPrivate, CreatedAt) VALUES ({Guid.NewGuid()}, {name}, 0, {createdAt})", Ct);
            }
        }

        await new DatabaseMigrator(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<DatabaseMigrator>.Instance).StartAsync(Ct);

        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AggregatorDbContext>();
            var slugs = await db.Environments.OrderBy(e => e.CreatedAt).Select(e => e.Slug).ToListAsync(Ct);
            Assert.Equal(["prod-eu", "prod-eu-2", "l1"], slugs);
        }
    }

    private ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.Configure<IdentityOptions>(AccountPolicy.Configure);
        services.AddSingleton<ILiveUpdates, NullLiveUpdates>();
        services.AddDbContext<AggregatorDbContext>(options => options.UseSqlite($"Data Source={DatabasePath}"));
        return services.BuildServiceProvider();
    }
}
