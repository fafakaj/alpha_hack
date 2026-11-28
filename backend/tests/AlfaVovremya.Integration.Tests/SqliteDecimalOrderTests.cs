using System.Globalization;
using AlfaVovremya.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Integration.Tests;

/// <summary>Состояние в S3 — файл SQLite. Сортировка decimal под ru-RU не должна ронять процесс (пропадали «Возможности»).</summary>
public sealed class SqliteDecimalOrderTests
{
    [Fact]
    public async Task Decimal_order_works_under_russian_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ru-RU");
        var file = Path.Combine(Path.GetTempPath(), $"alfa-decimals-{Guid.NewGuid():N}.sqlite");
        try
        {
            var options = new DbContextOptionsBuilder().UseSqlite($"Data Source={file};Pooling=False").AddInterceptors(SqliteInvariantDecimals.Instance).Options;
            await using var db = new DbContext(options);
            var sorted = await db.Database
                .SqlQueryRaw<decimal>("SELECT v AS Value FROM (SELECT '35.0' AS v UNION ALL SELECT '4.5' UNION ALL SELECT '120.25' UNION ALL SELECT '1E2') ORDER BY v COLLATE EF_DECIMAL DESC")
                .ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal([120.25m, 100m, 35m, 4.5m], sorted);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            File.Delete(file);
        }
    }
}
