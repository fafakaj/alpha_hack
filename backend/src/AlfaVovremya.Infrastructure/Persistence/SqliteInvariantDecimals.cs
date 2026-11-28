using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>
/// SQLite хранит decimal текстом с точкой («35.0»), а сортирует через сравнение EF_DECIMAL. EF разбирает числа в нём
/// по текущей культуре, у API это ru-RU с запятой: ORDER BY по сумме или приоритету бросал FormatException внутри
/// обратного вызова SQLite и ронял весь процесс (так пропадали «Возможности» в бэк-офисе). Перерегистрируем сравнение
/// с инвариантной культурой после того, как EF настроил соединение; русское форматирование сообщений не меняется.
/// </summary>
public sealed class SqliteInvariantDecimals : DbConnectionInterceptor
{
    public static readonly SqliteInvariantDecimals Instance = new();

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Register(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Register(connection);
        return Task.CompletedTask;
    }

    internal static void Register(DbConnection connection)
    {
        if (connection is SqliteConnection sqlite) sqlite.CreateCollation("EF_DECIMAL", (string x, string y) => decimal.Compare(Parse(x), Parse(y)));
    }

    private static decimal Parse(string value) => decimal.Parse(value, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
}
