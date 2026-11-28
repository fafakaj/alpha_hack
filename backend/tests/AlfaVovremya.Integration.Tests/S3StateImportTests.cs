using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AlfaVovremya.Infrastructure.Persistence;
using AlfaVovremya.Infrastructure.Documents;
using Amazon.S3;
using Microsoft.Extensions.Options;
using AlfaVovremya.TestKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace AlfaVovremya.Integration.Tests;

[Collection(PostgresCollection.Name)]
public sealed class S3StateImportTests(PostgresFixture postgres) : S3StorageTest
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Legacy_application_file_pending_step_and_tokens_survive_import_and_restart(bool publishedSchema)
    {
        var source = await ApiFactory.CreateDatabaseAsync(postgres);
        var inn = SeedPersonas.Get("coffee").Inn;
        var path = $"/api/v1/companies/{inn}/applications";
        var bytes = Encoding.UTF8.GetBytes("%PDF-1.7\nДокумент до перехода на S3");
        Guid id, document;
        string clientToken, analystToken, before;
        await using (var old = new ApiFactory(source))
        {
            using var client = await old.CreateClientForAsync(inn);
            clientToken = client.DefaultRequestHeaders.Authorization!.Parameter!;
            using var bank = old.CreateClient();
            analystToken = await ApiSecurityTests.LoginAsync(bank);
            using var response = await client.PostAsJsonAsync(path, ApiSecurityTests.OverdraftRequest(), Ct);
            response.EnsureSuccessStatusCode();
            id = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
            var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new("application/pdf");
            using var form = new MultipartFormDataContent { { content, "file", "legacy.pdf" } };
            using var upload = await client.PostAsync($"{path}/{id}/documents", form, Ct);
            upload.EnsureSuccessStatusCode();
            document = (await upload.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("documents")[0].GetProperty("id").GetGuid();
            before = await client.GetStringAsync($"{path}/{id}", Ct);
        }
        if (publishedSchema)
        {
            await using var connection = new Npgsql.NpgsqlConnection(source);
            await connection.OpenAsync(Ct);
            await using var legacy = new Npgsql.NpgsqlCommand("""
                ALTER TABLE application_documents DROP COLUMN IF EXISTS "BankReceivedAt", DROP COLUMN IF EXISTS "BankReceivedBy";
                ALTER TABLE application_history DROP COLUMN IF EXISTS "CollateralFinding", DROP COLUMN IF EXISTS "Contact", DROP COLUMN IF EXISTS "ContactClosed";
                ALTER TABLE agent_mandates ADD COLUMN IF NOT EXISTS "PendingRenewal" jsonb;
                ALTER TABLE loans ADD COLUMN IF NOT EXISTS "PlanChanges" jsonb;
                CREATE TABLE IF NOT EXISTS login_windows(subject varchar(64) PRIMARY KEY, hits integer NOT NULL, expires_at timestamptz NOT NULL);
                INSERT INTO login_windows VALUES ('existing',3,'2026-11-30T11:00:00Z');
                INSERT INTO agent_mandates ("Id","AgentId","AgentName","AgentOrganization","CompanyInn","Rights","TermDays",
                    "Status","RequestedAt","ValidUntil","PendingRenewal")
                VALUES (gen_random_uuid(),'agent','Агент','Банк',@inn,1,30,'Pending',now(),now(), '{"days":30,"existing":true}');
                INSERT INTO loans ("Id","ApplicationId","CompanyInn","Product","ApprovedAmount","Rate","TermMonths","Status",
                    "OpenedOn","BusinessDate","PrincipalOutstanding","InterestDue","FeeDue","PenaltyDue","AdvanceBalance",
                    "DaysPastDue","ScheduleVersion","PlanChanges")
                VALUES (gen_random_uuid(),@id,@inn,'Overdraft',450000.00,17,12,'Active',current_date,current_date,
                    425000.99,0,0,0,0,0,1,'[{"revision":2,"date":"2026-11-30"}]');
                """, connection);
            legacy.Parameters.AddWithValue("inn", inn);
            legacy.Parameters.AddWithValue("id", id);
            await legacy.ExecuteNonQueryAsync(Ct);
        }
        await using (var services = postgres.CreateServices(new FixedTimeProvider(), settings: Settings))
        await using (var scope = services.CreateAsyncScope())
        {
            var importer = ActivatorUtilities.CreateInstance<PostgresStateImport>(scope.ServiceProvider);
            await importer.RunAsync(source, Ct);
            await Assert.ThrowsAsync<InvalidOperationException>(() => importer.RunAsync(source, Ct));
        }
        var copy = Directory.CreateTempSubdirectory("alfa-backup-test-");
        try
        {
            await using var sourceApi = Replica();
            var s3 = sourceApi.Services.GetRequiredService<IAmazonS3>();
            await s3.PutBucketAsync("restored", Ct);
            var sourceBackup = new ObjectStoreBackup(s3, Options.Create(new DocumentStoreOptions { Bucket = "documents" }));
            var destination = new ObjectStoreBackup(s3, Options.Create(new DocumentStoreOptions { Bucket = "restored" }));
            await sourceBackup.BackupAsync(copy.FullName, Ct);
            await destination.RestoreAsync(copy.FullName, Ct);
            var original = await s3.ListObjectsV2Async(new() { BucketName = "documents" }, Ct);
            foreach (var item in original.S3Objects!) await s3.DeleteObjectAsync("documents", item.Key, Ct);
        }
        finally { copy.Delete(recursive: true); }
        await using var api = Replica("restored");
        using var clientAfter = api.CreateClient();
        clientAfter.DefaultRequestHeaders.Authorization = new("Bearer", clientToken);
        Assert.Equal(before, await clientAfter.GetStringAsync($"{path}/{id}", Ct));
        using var analyst = api.CreateClient();
        analyst.DefaultRequestHeaders.Authorization = new("Bearer", analystToken);
        Assert.Equal(bytes, await analyst.GetByteArrayAsync($"/api/v1/backoffice/applications/{id}/documents/{document}", Ct));
        await using var check = api.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.Outbox.AnyAsync(m => m.SubjectId == id && m.ProcessedAt == null, Ct));
        if (publishedSchema)
        {
            Assert.Equal(30L, await db.Database.SqlQuery<long>($"""SELECT json_extract("PendingRenewal",'$.days') AS "Value" FROM agent_mandates""").SingleAsync(Ct));
            Assert.Equal(2L, await db.Database.SqlQuery<long>($"""SELECT json_extract("PlanChanges",'$[0].revision') AS "Value" FROM loans""").SingleAsync(Ct));
            Assert.Equal(3L, await db.Database.SqlQuery<long>($"""SELECT hits AS "Value" FROM login_windows WHERE subject='existing'""").SingleAsync(Ct));
        }
        Assert.Empty(await db.DocumentContents.ToListAsync(Ct));
    }
}
