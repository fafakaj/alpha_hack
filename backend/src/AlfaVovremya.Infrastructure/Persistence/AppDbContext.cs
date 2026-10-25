using System.Text.Json;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Scoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class PipelineOptions
{
    public const string Section = "Pipeline";

    /// <summary>Пауза между шагами конвейера — чтобы на демо было видно движение по этапам.</summary>
    public int StepDelayMs { get; set; } = 1200;

    public bool RunWorker { get; set; } = true;
    public int PollIntervalMs { get; set; } = 500;

    /// <summary>Сколько сбоев шага (исключений) до dead letter. Недоступность источника сюда не входит — это повтор.</summary>
    public int MaxAttempts { get; set; } = 8;

    /// <summary>Параллельных обработчиков конвейера в одном экземпляре API.</summary>
    public int Parallelism { get; set; } = 4;
}

/// <summary>Сообщение transactional outbox: «выполни следующий шаг конвейера для заявки».</summary>
public sealed class OutboxMessage
{
    public const string PipelineStep = "PipelineStep";

    public long Id { get; set; }
    public Guid ApplicationId { get; set; }
    public string Type { get; set; } = PipelineStep;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    /// <summary>Сколько раз сообщение брали в работу (включая повторы при недоступности источника).</summary>
    public int Attempts { get; set; }

    /// <summary>Сколько раз шаг упал с ошибкой: при MaxAttempts — dead letter.</summary>
    public int Failures { get; set; }

    /// <summary>Аренда: до этого момента сообщение обрабатывает один из воркеров.</summary>
    public DateTimeOffset? LockedUntil { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }
    public string? LastError { get; set; }
}

/// <summary>Содержимое документа заявки. В целевой версии — объектное хранилище с шифрованием (MinIO/S3).</summary>
public sealed class DocumentContent
{
    public Guid DocumentId { get; set; }
    public Guid ApplicationId { get; set; }
    public string ContentType { get; set; } = "";
    public byte[] Content { get; set; } = [];
    public DateTimeOffset StoredAt { get; set; }
}

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, IOptions<PipelineOptions> pipeline, TimeProvider clock) : DbContext(options)
{
    public DbSet<LoanApplication> Applications => Set<LoanApplication>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<DocumentContent> DocumentContents => Set<DocumentContent>();
    public DbSet<Feed.FeedArticleRow> FeedArticles => Set<Feed.FeedArticleRow>();
    public DbSet<Feed.FeedEventRow> FeedEvents => Set<Feed.FeedEventRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>("application_number_seq").StartsAt(1001);

        modelBuilder.Entity<LoanApplication>(b =>
        {
            b.ToTable("loan_applications");
            b.HasKey(a => a.Id);
            b.Property(a => a.Number).HasDefaultValueSql("nextval('application_number_seq')");
            b.HasIndex(a => a.Number).IsUnique();
            b.Property(a => a.CompanyInn).HasMaxLength(12).IsRequired();
            b.Property(a => a.Product).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Source).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Amount).HasPrecision(18, 2);
            b.Property(a => a.CollateralValue).HasPrecision(18, 2);
            b.Property(a => a.PipelineIssue).HasMaxLength(500);
            JsonColumn(b.Property(a => a.PartialSnapshot));
            JsonColumn(b.Property(a => a.StatementProfile));
            b.Property(a => a.Purpose).HasMaxLength(200);
            b.Property(a => a.IdempotencyKey).HasMaxLength(100);
            b.Property(a => a.Version).IsRowVersion(); // xmin в Postgres: оптимистичная блокировка
            b.ComplexProperty(a => a.Consents);
            JsonColumn(b.Property(a => a.Snapshot));
            JsonColumn(b.Property(a => a.Decision));
            b.HasIndex(a => a.CompanyInn);
            b.HasIndex(a => a.Status);
            b.HasIndex(a => new { a.CompanyInn, a.IdempotencyKey }).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");

            b.OwnsMany(a => a.History, h =>
            {
                h.ToTable("application_history");
                h.WithOwner().HasForeignKey("ApplicationId");
                h.Property<long>("Id");
                h.HasKey("Id");
                h.Property(e => e.From).HasConversion<string>().HasMaxLength(20);
                h.Property(e => e.To).HasConversion<string>().HasMaxLength(20);
                h.Property(e => e.Actor).HasMaxLength(100);
                h.Property(e => e.Note).HasMaxLength(500);
            });
            b.Navigation(a => a.History).UsePropertyAccessMode(PropertyAccessMode.Field);

            b.OwnsMany(a => a.Documents, d =>
            {
                d.ToTable("application_documents");
                d.WithOwner().HasForeignKey("ApplicationId");
                d.HasKey(x => x.Id);
                d.Property(x => x.Id).ValueGeneratedNever(); // ключ задаёт домен: без этого EF сочтёт документ существующим
                d.Property(x => x.FileName).HasMaxLength(120);
                d.Property(x => x.ContentType).HasMaxLength(100);
                d.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                d.Property(x => x.Sha256).HasMaxLength(64);
            });
            b.Navigation(a => a.Documents).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable("outbox_messages");
            b.HasKey(m => m.Id);
            b.Property(m => m.Type).HasMaxLength(50);
            b.HasIndex(m => new { m.ProcessedAt, m.AvailableAt });
        });

        modelBuilder.Entity<DocumentContent>(b =>
        {
            b.ToTable("document_contents");
            b.HasKey(d => d.DocumentId);
            b.Property(d => d.ContentType).HasMaxLength(100);
            b.HasIndex(d => d.ApplicationId);
        });

        modelBuilder.Entity<Feed.FeedArticleRow>(b =>
        {
            b.ToTable("feed_articles");
            b.HasKey(a => a.Id);
            b.Property(a => a.Id).HasMaxLength(60);
            b.Property(a => a.Kind).HasMaxLength(20);
            b.Property(a => a.Title).HasMaxLength(200);
            b.Property(a => a.Body).HasMaxLength(1000);
            b.Property(a => a.Source).HasMaxLength(200);
            b.Property(a => a.UpdatedBy).HasMaxLength(100);
            b.Property(a => a.Targeting).HasColumnType("jsonb");
        });

        modelBuilder.Entity<Feed.FeedEventRow>(b =>
        {
            b.ToTable("feed_events");
            b.HasKey(e => e.Id);
            b.Property(e => e.CompanyInn).HasMaxLength(12);
            b.Property(e => e.ItemId).HasMaxLength(80);
            b.Property(e => e.ItemKind).HasMaxLength(20);
            b.Property(e => e.Type).HasMaxLength(20);
            b.HasIndex(e => new { e.ItemKind, e.Type, e.At });
            b.HasIndex(e => e.CompanyInn);
        });
    }

    /// <summary>
    /// Transactional outbox: если заявка перешла в автоматический статус, в той же транзакции
    /// пишем сообщение для worker-а. Потерять шаг конвейера при падении процесса нельзя.
    /// </summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var aggregates = ChangeTracker.Entries<LoanApplication>().Select(e => e.Entity).ToList();
        foreach (var application in aggregates)
        {
            foreach (var changed in application.DomainEvents.OfType<ApplicationStatusChanged>())
            {
                if (!StatusTransitions.Automatic.Contains(changed.To)) continue;
                Outbox.Add(new OutboxMessage
                {
                    ApplicationId = application.Id,
                    CreatedAt = now,
                    AvailableAt = now.AddMilliseconds(pipeline.Value.StepDelayMs),
                });
            }
            application.ClearDomainEvents();
        }
        return await base.SaveChangesAsync(cancellationToken);
    }

    private static void JsonColumn<T>(PropertyBuilder<T?> property) where T : class
    {
        property
            .HasColumnType("jsonb")
            .HasConversion(
                v => v == null ? null : JsonSerializer.Serialize(v, Json.Options),
                v => v == null ? null : JsonSerializer.Deserialize<T>(v, Json.Options),
                new ValueComparer<T?>(
                    (a, b) => JsonSerializer.Serialize(a, Json.Options) == JsonSerializer.Serialize(b, Json.Options),
                    v => v == null ? 0 : JsonSerializer.Serialize(v, Json.Options).GetHashCode(),
                    v => v == null ? null : JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, Json.Options), Json.Options)));
    }
}

/// <summary>Нужен только для `dotnet ef migrations` — без запуска Api.</summary>
public sealed class DesignTimeDbContextFactory : Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=localhost;Database=alfa;Username=alfa;Password=design-time-only")
            .Options;
        return new AppDbContext(options, Options.Create(new PipelineOptions()), TimeProvider.System);
    }
}

internal static class SnapshotTypes
{
    // Явные ссылки, чтобы тримминг/рефлексия не потеряли типы jsonb-колонок
    public static readonly Type[] All = [typeof(EnrichmentSnapshot), typeof(Decision), typeof(EnrichmentParts), typeof(AccountProfile)];
}
