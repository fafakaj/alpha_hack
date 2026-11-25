using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AlfaVovremya.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261125194500_SharedLoginWindows")]
public sealed class SharedLoginWindows : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE login_windows (subject varchar(64) PRIMARY KEY, hits integer NOT NULL, expires_at timestamptz NOT NULL);
            CREATE INDEX ix_login_windows_expiry ON login_windows (expires_at);
            """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE login_windows");
}
