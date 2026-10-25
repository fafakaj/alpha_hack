using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Products;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Миграции на базе со «старыми» данными — так, как они применятся на уже работающем стенде.</summary>
[Collection(PostgresCollection.Name)]
public sealed class MigrationTests(PostgresFixture postgres)
{
    private readonly FixedTimeProvider _clock = new();

    [Fact]
    public async Task Unique_open_application_index_cancels_older_duplicates_from_before()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = "migration_" + Guid.NewGuid().ToString("N")[..8];
        await using var services = postgres.CreateServices(_clock, database: database);
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();

        // База до индекса: у кофейни две открытые заявки на овердрафт (так было возможно при одновременной подаче)
        await migrator.MigrateAsync(migrations[^2], ct);
        var older = Submit();
        _clock.Now += TimeSpan.FromMinutes(1);
        var newer = Submit();
        db.Applications.AddRange(older, newer);
        await db.SaveChangesAsync(ct);

        await migrator.MigrateAsync(cancellationToken: ct);

        var applications = await db.Applications.AsNoTracking().ToListAsync(ct);
        Assert.Equal(ApplicationStatus.Cancelled, applications.Single(a => a.Id == older.Id).Status);
        Assert.Equal(ApplicationStatus.Submitted, applications.Single(a => a.Id == newer.Id).Status);
        Assert.Contains(applications.Single(a => a.Id == older.Id).History, h => h.Actor == "Миграция" && h.To == ApplicationStatus.Cancelled);
    }

    private LoanApplication Submit() => LoanApplication.Submit(
        new Inn(SeedPersonas.Get("coffee").Inn), ProductCode.Overdraft, 450_000, 12, "Тест", false, false,
        new ConsentSet(true, true, true), ApplicationSource.Manual, "Клиент", null, _clock.GetUtcNow());
}
