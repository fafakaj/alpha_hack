using System.Text.Json;
using AlfaVovremya.Application.Agents;
using AlfaVovremya.Application.Notifications;
using AlfaVovremya.Application.Pipeline;
using AlfaVovremya.Domain.Agents;
using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Autonomy;
using AlfaVovremya.Domain.Borrowers;
using AlfaVovremya.Domain.Common;
using AlfaVovremya.Domain.Lending;
using AlfaVovremya.Domain.Offers;
using AlfaVovremya.Domain.Scoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Options;
using AlfaVovremya.Infrastructure.Documents;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class PipelineOptions
{
    public const string Section = "Pipeline";

    /// <summary>Пауза между шагами конвейера — чтобы на демо было видно движение по этапам.</summary>
    public int StepDelayMs { get; set; } = 1200;

    public bool RunWorker { get; set; } = true;
    public int PollIntervalMs { get; set; } = 500;

    /// <summary>После стольких попыток шага сообщение уходит в dead letter, а заявка — в список «требуют внимания».</summary>
    public int MaxAttempts { get; set; } = 8;

    /// <summary>Сколько сообщений worker берёт в аренду за один заход.</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>Сколько сообщений пачки обрабатываются одновременно (внешние вызовы идут параллельно).</summary>
    public int Concurrency { get; set; } = 4;

    /// <summary>
    /// Своя параллельность для вида сообщений: <c>Pipeline:KindConcurrency:OfferScan = 1</c>. Не задана — <see cref="Concurrency"/>.
    /// У каждого вида свой цикл: долгий скан предложений не задерживает заявки.
    /// </summary>
    public Dictionary<OutboxKind, int> KindConcurrency { get; set; } = [];

    /// <summary>
    /// Срок аренды сообщения. Если экземпляр упал посреди шага, после этого срока сообщение
    /// подхватит другой экземпляр. Должен быть заметно больше самого долгого шага (обогащение — до 8 с).
    /// </summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>Сколько дней хранить успешно обработанные сообщения outbox: потом их удаляет <c>OutboxCleaner</c>. Dead letter не удаляется.</summary>
    public int OutboxRetentionDays { get; set; } = 7;

    /// <summary>Как часто запускать очистку outbox.</summary>
    public int OutboxCleanupIntervalMinutes { get; set; } = 60;
}

/// <summary>Сообщение transactional outbox: «выполни работу такого-то вида для такого-то объекта».</summary>
public sealed class OutboxMessage
{
    public long Id { get; set; }
    public OutboxKind Kind { get; set; } = OutboxKind.Pipeline;

    /// <summary>Заявка, кредит или компания — определяет <see cref="Kind"/>, внешнего ключа нет.</summary>
    public Guid SubjectId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
    public string? LastError { get; set; }

    /// <summary>Уточнение для обработчика. У конвейера — статус заявки, для которого записан шаг: если она ушла дальше, сообщение пропускается.</summary>
    public string? Step { get; set; }

    /// <summary>Аренда: до этого момента сообщение обрабатывает экземпляр <see cref="LockedBy"/>, другие его не берут.</summary>
    public DateTimeOffset? LockedUntil { get; set; }

    public string? LockedBy { get; set; }

    /// <summary>Контекст трассы запроса, который поставил сообщение: шаг worker-а продолжает её.</summary>
    public string? TraceParent { get; set; }
}

/// <summary>Содержимое загруженного документа (выписки). Отдельно от заявки: агрегат не тянет байты при каждом чтении.</summary>
public sealed class StoredDocument
{
    public Guid Id { get; set; }
    public Guid ApplicationId { get; set; }
    public byte[] Content { get; set; } = [];
    public string Sha256 { get; set; } = "";
    public DateTimeOffset StoredAt { get; set; }
}

/// <summary>Статусы, в которых заявка не занимает продукт: завершена или ещё не ушла в банк (черновик агента).</summary>
file static class ClosedStatuses
{
    public static readonly string SqlList = string.Join(", ", new[] { ApplicationStatus.Rejected, ApplicationStatus.Cancelled, ApplicationStatus.Disbursed, ApplicationStatus.Draft, ApplicationStatus.AwaitingClient }.Select(s => $"'{s}'"));
}

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, IOptions<PipelineOptions> pipeline) : DbContext(options)
{
    /// <summary>
    /// Одна открытая заявка компании на продукт — атомарно, на уровне БД: проверка в сервисе не спасает от двух
    /// одновременных подач без Idempotency-Key. Список открытых статусов — как в <c>OwnExposures.IsOpen</c>.
    /// </summary>
    public const string OpenApplicationIndex = "ux_loan_applications_open_product";

    public DbSet<LoanApplication> Applications => Set<LoanApplication>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<DraftCheck> DraftChecks => Set<DraftCheck>();
    public DbSet<StoredDocument> DocumentContents => Set<StoredDocument>();
    public DbSet<DocumentObject> DocumentObjects => Set<DocumentObject>();

    /// <summary>Ключи Data Protection (подпись bearer-токенов бэк-офиса): общие для всех экземпляров API и переживают перезапуск.</summary>
    public DbSet<DataProtectionKeyRecord> DataProtectionKeys => Set<DataProtectionKeyRecord>();
    public DbSet<ClientCredential> ClientCredentials => Set<ClientCredential>();
    public DbSet<AgentMandate> AgentMandates => Set<AgentMandate>();
    public DbSet<AgentCommission> AgentCommissions => Set<AgentCommission>();
    public DbSet<ClientCashback> ClientCashbacks => Set<ClientCashback>();
    public DbSet<AgentAgreement> AgentAgreements => Set<AgentAgreement>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<Loan> Loans => Set<Loan>();
    public DbSet<AiAction> AiActions => Set<AiAction>();
    public DbSet<BankOffer> BankOffers => Set<BankOffer>();
    public DbSet<OfferPreference> OfferPreferences => Set<OfferPreference>();
    public DbSet<OfferCampaign> OfferCampaigns => Set<OfferCampaign>();

    /// <summary>Не больше одного незакрытого доступа на пару агент–клиент.</summary>
    public const string OpenMandateIndex = "ux_agent_mandates_open";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        DraftCheckStore.Configure(modelBuilder);
        var sqlite = Database.IsSqlite();
        if (!sqlite) modelBuilder.HasSequence<long>("application_number_seq").StartsAt(1001);
        modelBuilder.Entity<DataProtectionKeyRecord>().ToTable("data_protection_keys");
        modelBuilder.Entity<ClientCredential>(e =>
        {
            e.ToTable("client_credentials");
            e.HasKey(c => c.Inn);
            e.Property(c => c.Inn).HasMaxLength(12);
        });

        modelBuilder.Entity<LoanApplication>(b =>
        {
            b.ToTable("loan_applications");
            b.HasKey(a => a.Id);
            if (!sqlite) b.Property(a => a.Number).HasDefaultValueSql("nextval('application_number_seq')");
            b.HasIndex(a => a.Number).IsUnique();
            b.Property(a => a.CompanyInn).HasMaxLength(12).IsRequired();
            b.Property(a => a.Product).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Source).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.CashbackRate).HasPrecision(9, 6);
            b.Property(a => a.Amount).HasPrecision(18, 2);
            b.Property(a => a.CollateralType).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.CollateralValue).HasPrecision(18, 2);
            b.Ignore(a => a.Pledge);
            b.Property(a => a.Channel).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.AgentId).HasMaxLength(40);
            b.Property(a => a.AgentName).HasMaxLength(100);
            b.Property(a => a.AgentOrganization).HasMaxLength(100);
            b.Ignore(a => a.VisibleToClient);
            b.HasIndex(a => a.AgentId).HasFilter("\"AgentId\" IS NOT NULL");
            b.Property(a => a.Purpose).HasMaxLength(200);
            b.Property(a => a.IdempotencyKey).HasMaxLength(100);
            b.Property(a => a.StallReason).HasMaxLength(200);
            b.Ignore(a => a.IsStalled);
            b.Ignore(a => a.StallMessage);
            b.Property(a => a.Version).IsRowVersion(); // xmin в Postgres: оптимистичная блокировка
            b.ComplexProperty(a => a.Consents);
            JsonColumn(b.Property(a => a.Snapshot).HasField("_snapshot").UsePropertyAccessMode(PropertyAccessMode.Field));
            b.Property<string?>(SnapshotArchive.KeyColumn).HasMaxLength(120);
            b.Property<string?>(SnapshotArchive.HashColumn).HasMaxLength(64);
            JsonColumn(b.Property(a => a.PartialSnapshot));
            JsonColumn(b.Property(a => a.Tranches));
            JsonColumn(b.Property(a => a.TrancheAdvice));
            JsonColumn(b.Property(a => a.Decision));
            JsonColumn(b.Property(a => a.PendingDecision));
            b.HasIndex(a => a.CompanyInn);
            b.HasIndex(a => a.Status);
            b.HasIndex(a => a.StalledAt).HasFilter("\"StalledAt\" IS NOT NULL"); // список «требуют внимания»
            b.HasIndex(a => new { a.CompanyInn, a.IdempotencyKey }).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
            b.HasIndex(a => new { a.CompanyInn, a.Product }, OpenApplicationIndex).IsUnique().HasFilter($"\"Status\" NOT IN ({ClosedStatuses.SqlList})");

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
                h.Property(e => e.Role).HasConversion<string>().HasMaxLength(20);
                h.Property(e => e.ActorId).HasMaxLength(100);
                JsonColumn(h.Property(e => e.Contact));
                h.Property(e => e.CollateralFinding).HasConversion<string>().HasMaxLength(30);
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
                JsonColumn(d.Property(x => x.Statement));
            });
            b.Navigation(a => a.Documents).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<StoredDocument>(b =>
        {
            b.ToTable("document_contents");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Sha256).HasMaxLength(64);
            b.HasIndex(x => x.ApplicationId);
        });

        modelBuilder.Entity<DocumentObject>(b =>
        {
            b.ToTable("document_objects");
            b.HasKey(x => x.Id);
            b.Property(x => x.Id).ValueGeneratedNever();
            b.Property(x => x.Key).HasMaxLength(120);
            b.Property(x => x.Sha256).HasMaxLength(64);
            b.Property(x => x.ContentType).HasMaxLength(100);
            b.HasIndex(x => x.Key).IsUnique().HasFilter("\"Key\" IS NOT NULL");
            b.HasIndex(x => x.ApplicationId);
        });

        modelBuilder.Entity<OutboxMessage>(b =>
        {
            b.ToTable("outbox_messages");
            b.HasKey(m => m.Id);
            b.Property(m => m.Kind).HasConversion<string>().HasMaxLength(20).HasDefaultValue(OutboxKind.Pipeline).HasSentinel(OutboxKind.Pipeline);
            b.Property(m => m.Step).HasMaxLength(20);
            b.Property(m => m.LockedBy).HasMaxLength(100);
            b.Property(m => m.TraceParent).HasMaxLength(60);
            b.HasIndex(m => new { m.Kind, m.ProcessedAt, m.AvailableAt });
        });

        modelBuilder.Entity<AgentMandate>(b =>
        {
            JsonColumn(b.Property(m => m.PendingRenewal));
            b.ToTable("agent_mandates");
            b.HasKey(m => m.Id);
            b.Property(m => m.Id).ValueGeneratedNever();
            b.Property(m => m.AgentId).HasMaxLength(40);
            b.Property(m => m.AgentName).HasMaxLength(100);
            b.Property(m => m.AgentOrganization).HasMaxLength(100);
            b.Property(m => m.CompanyInn).HasMaxLength(12);
            b.Property(m => m.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(m => m.DecidedBy).HasMaxLength(100);
            b.Property(m => m.Version).IsRowVersion();
            b.Ignore(m => m.Agent);
            b.HasIndex(m => m.CompanyInn);
            b.HasIndex(m => new { m.AgentId, m.CompanyInn }, OpenMandateIndex).IsUnique().HasFilter("\"Status\" IN ('Pending', 'Active')");
        });

        modelBuilder.Entity<AgentCommission>(b =>
        {
            b.ToTable("agent_commissions");
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).ValueGeneratedNever();
            b.Property(c => c.AgentId).HasMaxLength(40);
            b.Property(c => c.BaseAmount).HasPrecision(18, 2);
            b.Property(c => c.Amount).HasPrecision(18, 2);
            b.Property(c => c.Rate).HasPrecision(9, 6);
            b.Property(c => c.TrancheNo).HasDefaultValue(1).HasSentinel(1);
            b.HasIndex(c => new { c.ApplicationId, c.TrancheNo }).IsUnique(); // одно вознаграждение на выдачу или транш, что бы ни повторял конвейер
            b.HasIndex(c => c.AgentId);
            // Вознаграждение не переживает заявку: сброс демо-стенда удаляет их вместе
            b.HasOne<LoanApplication>().WithMany().HasForeignKey(c => c.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ClientCashback>(b =>
        {
            b.ToTable("client_cashbacks");
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).ValueGeneratedNever();
            b.Property(c => c.CompanyInn).HasMaxLength(12).IsRequired();
            b.Property(c => c.BaseAmount).HasPrecision(18, 2);
            b.Property(c => c.Amount).HasPrecision(18, 2);
            b.Property(c => c.Rate).HasPrecision(9, 6);
            b.Property(c => c.TrancheNo).HasDefaultValue(1).HasSentinel(1);
            b.HasIndex(c => new { c.ApplicationId, c.TrancheNo }).IsUnique(); // один возврат на выдачу или транш
            b.HasIndex(c => c.CompanyInn);
            b.HasOne<LoanApplication>().WithMany().HasForeignKey(c => c.ApplicationId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AgentAgreement>(b =>
        {
            b.ToTable("agent_agreements");
            b.HasKey(a => a.Id);
            b.Property(a => a.Id).ValueGeneratedNever();
            b.Property(a => a.AgentId).HasMaxLength(40);
            b.Property(a => a.Number).HasMaxLength(30);
            b.Property(a => a.LegalName).HasMaxLength(160);
            b.Property(a => a.Inn).HasMaxLength(12);
            b.Property(a => a.Ogrnip).HasMaxLength(15);
            b.Property(a => a.TaxRegime).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Rate).HasPrecision(9, 6);
            b.Property(a => a.MaxAmount).HasPrecision(18, 2);
            b.HasIndex(a => a.AgentId).IsUnique(); // один договор на агента
        });

        modelBuilder.Entity<Notification>(b =>
        {
            b.ToTable("notifications");
            b.HasKey(n => n.Id);
            b.Property(n => n.Id).ValueGeneratedNever();
            b.Property(n => n.Role).HasConversion<string>().HasMaxLength(20);
            b.Property(n => n.RecipientId).HasMaxLength(40);
            b.Property(n => n.Title).HasMaxLength(160);
            b.Property(n => n.Text).HasMaxLength(500);
            b.HasIndex(n => new { n.Role, n.RecipientId, n.CreatedAt });
        });

        LoanModelConfiguration.Apply(modelBuilder, sqlite);
        OfferModelConfiguration.Apply(modelBuilder);
        modelBuilder.Entity<AiAction>(b =>
        {
            b.ToTable("ai_actions");
            b.HasKey(a => a.Id);
            b.Property(a => a.Id).ValueGeneratedNever();
            b.Property(a => a.Role).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(a => a.ActorId).HasMaxLength(40);
            b.Property(a => a.CompanyInn).HasMaxLength(12);
            b.Property(a => a.Request).HasMaxLength(500);
            b.Property(a => a.Tool).HasMaxLength(40);
            b.Property(a => a.Input).HasColumnType("jsonb");
            b.Property(a => a.Model).HasMaxLength(60);
            b.Property(a => a.DecidedBy).HasMaxLength(100);
            b.HasIndex(a => new { a.ActorId, a.At });
        });
        FeedModelConfiguration.Apply(modelBuilder);
        if (sqlite) ObjectStateSchema.Configure(modelBuilder);
    }

    /// <summary>
    /// Transactional outbox: если заявка перешла в автоматический статус, в той же транзакции
    /// пишем сообщение для worker-а. Потерять шаг конвейера при падении процесса нельзя.
    /// Срок шага — по <c>now()</c> БД, как аренда и паузы worker-а: часы экземпляра, принявшего заявку, могут спешить или отставать.
    /// </summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        if (Database.IsSqlite()) Database.AutoTransactionBehavior = AutoTransactionBehavior.Always;
        var steps = new List<OutboxMessage>();
        var revisedDrafts = await DraftCheckStore.TrackDraftsAsync(this, steps, cancellationToken);
        var aggregates = ChangeTracker.Entries<LoanApplication>().Select(e => e.Entity).ToList();
        foreach (var application in aggregates)
        {
            foreach (var step in application.DomainEvents.Select(PipelineStep))
            {
                if (step is not { } status || !StatusTransitions.Automatic.Contains(status)) continue;
                steps.Add(new OutboxMessage { SubjectId = application.Id, Step = status.ToString() });
            }
            foreach (var changed in application.DomainEvents.OfType<ApplicationStatusChanged>())
            {
                Notifications.AddRange(NotificationRules.For(application, changed));
                if (changed.To == ApplicationStatus.Scoring && application.Snapshot is not null)
                    steps.Add(new OutboxMessage { Kind = OutboxKind.OfferScan, SubjectId = Guid.CreateVersion7(), Step = application.CompanyInn });
                // Вознаграждение — в той же транзакции, что и выдача: второй раз заявка в DISBURSED не перейдёт, а индекс подстрахует
                if (changed.To == ApplicationStatus.Disbursed && AgentCommission.For(application, changed.OccurredAt) is { } commission)
                    AgentCommissions.Add(commission);
                // Возврат клиенту за ИИ-ассистента — так же, в транзакции выдачи
                if (changed.To == ApplicationStatus.Disbursed && ClientCashback.For(application, changed.OccurredAt) is { } cashback)
                    ClientCashbacks.Add(cashback);
                // Кредит — там же: выданная заявка без кредита или два кредита на заявку невозможны (уникальный индекс)
                if (changed.To == ApplicationStatus.Disbursed && Loan.For(application, changed.OccurredAt) is { } loan)
                    Loans.Add(loan);
            }
            // Предложение банка закрывается вместе с заявкой: выдано или нет
            if (application.Source == ApplicationSource.BankOffer
                && application.DomainEvents.OfType<ApplicationStatusChanged>().LastOrDefault(e => e.To is ApplicationStatus.Disbursed or ApplicationStatus.Rejected or ApplicationStatus.Cancelled) is { } ended
                && await BankOffers.FirstOrDefaultAsync(o => o.ApplicationId == application.Id, cancellationToken) is { } offer)
                offer.Finish(ended.To == ApplicationStatus.Disbursed, ended.OccurredAt);
            application.ClearDomainEvents();
        }
        foreach (var offer in ChangeTracker.Entries<BankOffer>().Where(e => e.State == EntityState.Modified && e.Property(o => o.Status) is { IsModified: true, CurrentValue: OfferStatus.Sent }).Select(e => e.Entity).ToList())
            Notifications.AddRange(NotificationRules.For(offer));
        foreach (var entry in ChangeTracker.Entries<Loan>().Where(e => e.State == EntityState.Modified && e.Entity.IsRevolving))
        {
            var loan = entry.Entity;
            var day = entry.Property(l => l.BusinessDate);
            var threshold = loan.TermEnd.AddDays(-OfferPolicy.LimitExpiringDays);
            if (day.IsModified && day.OriginalValue < threshold && loan.BusinessDate >= threshold && loan.BusinessDate < loan.TermEnd && loan.Status != LoanStatus.Closed)
                steps.Add(new OutboxMessage { Kind = OutboxKind.OfferScan, SubjectId = Guid.CreateVersion7(), Step = loan.CompanyInn });
        }
        foreach (var loan in ChangeTracker.Entries<Loan>().Select(e => e.Entity).ToList())
        {
            foreach (var signal in loan.TakeRaisedSignals())
                Notifications.AddRange(NotificationRules.For(loan, signal));
            // Вознаграждение за следующие транши — в той же транзакции, что и их выдача
            foreach (var tranche in loan.TakeDisbursedTranches())
            {
                if (AgentCommission.For(loan, tranche, DateTimeOffset.UtcNow) is { } commission)
                    AgentCommissions.Add(commission);
                if (await Applications.FindAsync([loan.ApplicationId], cancellationToken) is { CashbackRate: not null } promised
                    && ClientCashback.For(promised, loan, tranche, DateTimeOffset.UtcNow) is { } cashback)
                    ClientCashbacks.Add(cashback);
            }
        }
        foreach (var mandate in ChangeTracker.Entries<AgentMandate>().Select(e => e.Entity).ToList())
        {
            foreach (var changed in mandate.DomainEvents.OfType<MandateChanged>())
                Notifications.AddRange(NotificationRules.For(mandate, changed));
            foreach (var change in mandate.DomainEvents.OfType<MandateTermsChanged>())
                Notifications.AddRange(NotificationRules.For(mandate, change));
            mandate.ClearDomainEvents();
        }
        if (steps.Count > 0)
        {
            var now = await StorageTimeAsync(cancellationToken);
            foreach (var message in steps)
            {
                message.CreatedAt = now;
                // Пауза шага — чтобы на демо было видно конвейер; проверкам черновика она не нужна
                message.AvailableAt = message.Kind == OutboxKind.Pipeline ? now.AddMilliseconds(pipeline.Value.StepDelayMs) : now;
            }
            Outbox.AddRange(steps);
        }
        foreach (var message in ChangeTracker.Entries<OutboxMessage>().Where(e => e.State == EntityState.Added))
            message.Entity.TraceParent ??= Observability.Tracing.Current;
        if (Database.IsSqlite()) await ObjectStateSchema.AssignNumbersAsync(this, cancellationToken);
        if (revisedDrafts.Count == 0) return await base.SaveChangesAsync(cancellationToken);
        // Правка условий и закрытие старых проверок становятся видны вместе. Worker может
        // закончить старую проверку во время правки: его результат не мешает сохранить новые условия.
        await using var transaction = Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(cancellationToken) : null;
        var written = await base.SaveChangesAsync(cancellationToken);
        foreach (var (id, revision) in revisedDrafts)
        {
            await DraftChecks.Where(c => c.ApplicationId == id && c.Revision < revision && c.Status != CheckStatus.Superseded)
                .ExecuteUpdateAsync(update => update.SetProperty(c => c.Status, CheckStatus.Superseded), cancellationToken);
        }
        if (transaction is not null) await transaction.CommitAsync(cancellationToken);
        return written;
    }

    internal Task<DateTimeOffset> StorageTimeAsync(CancellationToken ct) => Database.IsSqlite()
        ? Task.FromResult(DateTimeOffset.UtcNow)
        : Database.SqlQuery<DateTimeOffset>($"SELECT now() AS \"Value\"").SingleAsync(ct);

    /// <summary>Для какого статуса событие требует шага конвейера: переход в статус или перезапуск аналитиком.</summary>
    private static ApplicationStatus? PipelineStep(IDomainEvent domainEvent) => domainEvent switch
    {
        ApplicationStatusChanged changed => changed.To,
        PipelineResumed resumed => resumed.Status,
        _ => null,
    };

    internal static void JsonColumn<T>(PropertyBuilder<T?> property) where T : class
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
        return new AppDbContext(options, Options.Create(new PipelineOptions()));
    }
}

internal static class SnapshotTypes
{
    // Явные ссылки, чтобы тримминг/рефлексия не потеряли типы jsonb-колонок
    public static readonly Type[] All = [typeof(EnrichmentSnapshot), typeof(PartialSnapshot), typeof(Decision), typeof(StatementSummary), typeof(PendingDecision)];
}
