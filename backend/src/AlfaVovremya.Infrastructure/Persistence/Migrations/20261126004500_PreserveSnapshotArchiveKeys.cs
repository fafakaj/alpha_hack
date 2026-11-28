using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace AlfaVovremya.Infrastructure.Persistence.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261126004500_PreserveSnapshotArchiveKeys")]
public sealed class PreserveSnapshotArchiveKeys : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE loan_applications ADD COLUMN "SnapshotArchiveKey" varchar(120);
            DO $$ BEGIN
                IF to_regclass('snapshot_archives') IS NOT NULL THEN
                    UPDATE loan_applications AS a
                    SET "SnapshotArchiveKey" = s."Key", "SnapshotArchiveSha256" = s."Sha256"
                    FROM snapshot_archives AS s
                    WHERE a."Id" = s."ApplicationId" AND a."Snapshot" IS NULL
                        AND a."SnapshotArchiveSha256" IS NULL;
                END IF;
            END $$;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DO $$ BEGIN
                IF EXISTS (SELECT FROM loan_applications WHERE "SnapshotArchiveKey" IS NOT NULL) THEN
                    RAISE EXCEPTION 'Restore legacy snapshots with --archive-snapshots --restore before downgrading';
                END IF;
            END $$;
            ALTER TABLE loan_applications DROP COLUMN "SnapshotArchiveKey";
            """);
}
