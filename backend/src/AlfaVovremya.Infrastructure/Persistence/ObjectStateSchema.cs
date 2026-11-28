using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace AlfaVovremya.Infrastructure.Persistence;

internal sealed class NumberCounter
{
    public required string Name { get; init; }
    public long LastNumber { get; set; } = 1000;
}

internal static class ObjectStateSchema
{
    internal static void Configure(ModelBuilder model)
    {
        model.Entity<NumberCounter>().ToTable("number_counters").HasKey(c => c.Name);
        var utcTicks = new ValueConverter<DateTimeOffset, long>(
            value => value.UtcTicks, ticks => new DateTimeOffset(ticks, TimeSpan.Zero));
        foreach (var entity in model.Model.GetEntityTypes().ToList())
        {
            foreach (var property in entity.GetProperties())
            {
                if ((Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType) == typeof(DateTimeOffset))
                    property.SetValueConverter(utcTicks);
                if (property.GetColumnType() == "jsonb") property.SetColumnType("TEXT");
                if (property.IsConcurrencyToken && property.ClrType == typeof(uint))
                {
                    property.SetDefaultValue(1u);
                    model.Entity(entity.ClrType).ToTable(t => t.UseSqlReturningClause(false));
                }
            }
        }
    }

    internal static async Task CreateVersionTriggersAsync(AppDbContext db, CancellationToken ct)
    {
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var version = entity.FindProperty("Version");
            if (version?.IsConcurrencyToken != true) continue;
            var table = entity.GetTableName()!;
            // EF reads generated versions after the statement, including updates made with ExecuteUpdate.
            var sql = $"""
                CREATE TRIGGER IF NOT EXISTS "version_{table}" AFTER UPDATE ON "{table}"
                WHEN NEW."Version" = OLD."Version" BEGIN
                    UPDATE "{table}" SET "Version" = OLD."Version" + 1 WHERE rowid = NEW.rowid;
                END;
                """;
            await db.Database.ExecuteSqlRawAsync(sql, ct);
        }
    }

    internal static async Task AssignNumbersAsync(AppDbContext db, CancellationToken ct)
    {
        foreach (var entry in db.ChangeTracker.Entries()
            .Where(e => e.State == EntityState.Added && e.Entity is LoanApplication or Loan).ToList())
        {
            var number = entry.Property("Number");
            if (number.CurrentValue is not 0L) continue;
            var name = entry.Entity is Loan ? LoanModelConfiguration.NumberSequence : "application_number_seq";
            var counter = await db.Set<NumberCounter>().FindAsync([name], ct);
            if (counter is null)
            {
                counter = new NumberCounter { Name = name };
                db.Add(counter);
            }
            number.CurrentValue = ++counter.LastNumber;
        }
    }
}
