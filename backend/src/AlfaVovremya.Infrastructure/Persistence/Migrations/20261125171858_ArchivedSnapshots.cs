using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AlfaVovremya.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ArchivedSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SnapshotArchiveSha256",
                table: "loan_applications",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$ BEGIN
                    IF EXISTS (SELECT FROM loan_applications WHERE "SnapshotArchiveSha256" IS NOT NULL) THEN
                        RAISE EXCEPTION 'Restore snapshots with --archive-snapshots --restore before downgrading';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "SnapshotArchiveSha256",
                table: "loan_applications");
        }
    }
}
