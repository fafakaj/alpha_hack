using AlfaVovremya.Domain.Applications;
using AlfaVovremya.Domain.Lending;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>Таблицы кредита после выдачи (J3): кредит, график с версиями, журнал операций.</summary>
internal static class LoanModelConfiguration
{
    public const string NumberSequence = "loan_number_seq";

    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.HasSequence<long>(NumberSequence).StartsAt(1001);
        modelBuilder.Entity<Loan>(b =>
        {
            b.ToTable("loans");
            b.HasKey(l => l.Id);
            b.Property(l => l.Id).ValueGeneratedNever();
            b.Property(l => l.Number).HasDefaultValueSql($"nextval('{NumberSequence}')");
            b.HasIndex(l => l.Number).IsUnique();
            b.Property(l => l.CompanyInn).HasMaxLength(12);
            b.Property(l => l.Product).HasConversion<string>().HasMaxLength(20);
            b.Property(l => l.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(l => l.AgentId).HasMaxLength(40);
            b.Property(l => l.Rate).HasPrecision(9, 6);
            foreach (var money in new[] { nameof(Loan.ApprovedAmount), nameof(Loan.PrincipalOutstanding), nameof(Loan.InterestDue), nameof(Loan.FeeDue), nameof(Loan.PenaltyDue), nameof(Loan.AdvanceBalance), nameof(Loan.AccruedCarry) })
                b.Property<decimal>(money).HasPrecision(18, 2);
            b.Property(l => l.Version).IsRowVersion();
            b.Ignore(l => l.CurrentSchedule);
            b.Ignore(l => l.NextPayment);
            b.Ignore(l => l.IsRevolving);
            b.Ignore(l => l.MaxPayment);
            b.Property(l => l.Discrepancy).HasMaxLength(500);
            b.Ignore(l => l.OpenRestructuring);
            b.Ignore(l => l.OpenSignals);
            b.HasIndex(l => l.Discrepancy).HasFilter("\"Discrepancy\" IS NOT NULL");
            b.HasIndex(l => l.ApplicationId).IsUnique(); // один кредит на заявку, что бы ни повторял конвейер
            b.HasIndex(l => l.CompanyInn);
            b.HasIndex(l => new { l.Status, l.DaysPastDue }); // портфель банка
            // Кредит не переживает заявку: сброс демо-стенда удаляет их вместе
            b.HasOne<LoanApplication>().WithMany().HasForeignKey(l => l.ApplicationId).OnDelete(DeleteBehavior.Cascade);

            b.OwnsMany(l => l.Schedule, s =>
            {
                s.ToTable("loan_schedule_items");
                s.WithOwner().HasForeignKey("LoanId");
                s.HasKey(i => i.Id);
                s.Property(i => i.Id).ValueGeneratedNever();
                foreach (var money in new[] { nameof(LoanScheduleItem.Principal), nameof(LoanScheduleItem.Interest), nameof(LoanScheduleItem.Fee), nameof(LoanScheduleItem.PaidPrincipal), nameof(LoanScheduleItem.PaidInterest), nameof(LoanScheduleItem.PaidFee), nameof(LoanScheduleItem.AccruedInterest), nameof(LoanScheduleItem.AccruedFee) })
                    s.Property<decimal>(money).HasPrecision(18, 2);
                s.HasIndex("LoanId", nameof(LoanScheduleItem.ScheduleVersion), nameof(LoanScheduleItem.No)).IsUnique();
            });
            b.Navigation(l => l.Schedule).UsePropertyAccessMode(PropertyAccessMode.Field);

            b.OwnsMany(l => l.Operations, o =>
            {
                o.ToTable("loan_operations");
                o.WithOwner().HasForeignKey("LoanId");
                o.HasKey(x => x.Id);
                o.Property(x => x.Id).ValueGeneratedNever();
                o.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                o.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
                o.Property(x => x.Actor).HasMaxLength(100);
                o.Property(x => x.ActorId).HasMaxLength(100);
                o.Property(x => x.IdempotencyKey).HasMaxLength(100);
                o.Property(x => x.Note).HasMaxLength(200);
                // Платёж сторнируется один раз
                o.HasIndex(x => x.ReversalOf).IsUnique().HasFilter("\"ReversalOf\" IS NOT NULL");
                foreach (var money in new[] { nameof(LoanOperation.Amount), nameof(LoanOperation.Principal), nameof(LoanOperation.Interest), nameof(LoanOperation.Penalty), nameof(LoanOperation.Fee) })
                    o.Property<decimal>(money).HasPrecision(18, 2);
                o.HasIndex("LoanId", nameof(LoanOperation.No)).IsUnique();
                // Двойной платёж с одним ключом не пройдёт и при одновременных запросах
                o.HasIndex("LoanId", nameof(LoanOperation.IdempotencyKey)).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
            });
            b.Navigation(l => l.Operations).UsePropertyAccessMode(PropertyAccessMode.Field);

            b.OwnsMany(l => l.Signals, s =>
            {
                s.ToTable("loan_signals");
                s.WithOwner().HasForeignKey("LoanId");
                s.HasKey(x => x.Id);
                s.Property(x => x.Id).ValueGeneratedNever();
                s.Property(x => x.Code).HasConversion<string>().HasMaxLength(20);
                s.Property(x => x.Level).HasConversion<string>().HasMaxLength(10);
                s.Property(x => x.Message).HasMaxLength(300);
                s.Property(x => x.Advice).HasMaxLength(300);
                s.Ignore(x => x.IsOpen);
                // Открытый сигнал одного вида — один, даже если два обработчика пришли одновременно
                s.HasIndex("LoanId", nameof(LoanSignal.Code)).IsUnique().HasFilter("\"ResolvedAt\" IS NULL");
            });
            b.Navigation(l => l.Signals).UsePropertyAccessMode(PropertyAccessMode.Field);

            b.OwnsMany(l => l.Restructurings, r =>
            {
                r.ToTable("restructurings");
                r.WithOwner().HasForeignKey("LoanId");
                r.HasKey(x => x.Id);
                r.Property(x => x.Id).ValueGeneratedNever();
                r.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
                r.Property(x => x.Reason).HasMaxLength(300);
                r.Property(x => x.Comment).HasMaxLength(500);
                foreach (var who in new[] { nameof(Restructuring.RequestedBy), nameof(Restructuring.FirstSignedBy), nameof(Restructuring.FirstSignedLogin), nameof(Restructuring.DecidedBy) })
                    r.Property<string?>(who).HasMaxLength(100);
                r.Property(x => x.RequestedBy).IsRequired();
                r.Ignore(x => x.IsOpen);
                r.HasIndex("LoanId").IsUnique().HasFilter("\"Status\" IN ('Requested', 'AwaitingSecond')").HasDatabaseName("ux_restructurings_open");
            });
            b.Navigation(l => l.Restructurings).UsePropertyAccessMode(PropertyAccessMode.Field);

            b.OwnsMany(l => l.BucketMoves, m =>
            {
                m.ToTable("loan_bucket_moves");
                m.WithOwner().HasForeignKey("LoanId");
                m.HasKey(x => x.Id);
                m.Property(x => x.Id).ValueGeneratedNever();
                m.Property(x => x.From).HasConversion<string>().HasMaxLength(20);
                m.Property(x => x.To).HasConversion<string>().HasMaxLength(20);
            });
            b.Navigation(l => l.BucketMoves).UsePropertyAccessMode(PropertyAccessMode.Field);

            b.OwnsMany(l => l.Tranches, t =>
            {
                t.ToTable("tranches");
                t.WithOwner().HasForeignKey("LoanId");
                t.HasKey(x => x.Id);
                t.Property(x => x.Id).ValueGeneratedNever();
                t.Property(x => x.Amount).HasPrecision(18, 2);
                t.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
                t.Property(x => x.Purpose).HasMaxLength(120);
                t.Property(x => x.Document).HasMaxLength(120);
                t.Property(x => x.Comment).HasMaxLength(500);
                foreach (var who in new[] { nameof(Tranche.FirstSignedBy), nameof(Tranche.FirstSignedLogin), nameof(Tranche.DecidedBy) })
                    t.Property<string?>(who).HasMaxLength(100);
                t.Ignore(x => x.IsOpen);
                t.HasIndex("LoanId", nameof(Tranche.No)).IsUnique();
                // Второй запрос, пока первый не решён, не пройдёт и при одновременных запросах
                t.HasIndex("LoanId").IsUnique().HasFilter("\"Status\" = 'Requested'").HasDatabaseName("ux_tranches_requested");
            });
            b.Navigation(l => l.Tranches).UsePropertyAccessMode(PropertyAccessMode.Field);

            b.OwnsMany(l => l.PlanChanges, c =>
            {
                c.ToTable("tranche_plan_changes");
                c.WithOwner().HasForeignKey("LoanId");
                c.HasKey(x => x.Id);
                c.Property(x => x.Id).ValueGeneratedNever();
                c.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
                c.Property(x => x.Reason).HasMaxLength(300);
                c.Property(x => x.Comment).HasMaxLength(500);
                c.Property(x => x.Fingerprint).HasMaxLength(64);
                foreach (var who in new[] { nameof(TranchePlanChange.RequestedBy), nameof(TranchePlanChange.DecidedBy), nameof(TranchePlanChange.SignedBy) })
                    c.Property<string?>(who).HasMaxLength(100);
                c.Property(x => x.RequestedBy).IsRequired();
                AppDbContext.JsonColumn(c.Property<IReadOnlyList<PlanChangeLine>?>(nameof(TranchePlanChange.Lines)));
                c.Property(nameof(TranchePlanChange.Lines)).IsRequired();
                c.Ignore(x => x.IsOpen);
                // Открытый запрос — один, даже если два пришли одновременно
                c.HasIndex("LoanId").IsUnique().HasFilter("\"Status\" IN ('Requested', 'AwaitingSignature')").HasDatabaseName("ux_tranche_plan_changes_open");
            });
            b.Navigation(l => l.PlanChanges).UsePropertyAccessMode(PropertyAccessMode.Field);

            b.OwnsMany(l => l.TrancheDocuments, d =>
            {
                d.ToTable("tranche_documents");
                d.WithOwner().HasForeignKey("LoanId");
                d.HasKey(x => x.Id);
                d.Property(x => x.Id).ValueGeneratedNever();
                d.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
                d.Property(x => x.FileName).HasMaxLength(120);
                d.Property(x => x.ContentType).HasMaxLength(100);
            });
            b.Navigation(l => l.TrancheDocuments).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
    }
}
