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
            foreach (var money in new[] { nameof(Loan.ApprovedAmount), nameof(Loan.PrincipalOutstanding), nameof(Loan.InterestDue), nameof(Loan.FeeDue), nameof(Loan.PenaltyDue), nameof(Loan.AdvanceBalance) })
                b.Property<decimal>(money).HasPrecision(18, 2);
            b.Property(l => l.Version).IsRowVersion();
            b.Ignore(l => l.CurrentSchedule);
            b.Ignore(l => l.NextPayment);
            b.Ignore(l => l.IsRevolving);
            b.Ignore(l => l.MaxPayment);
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
                foreach (var money in new[] { nameof(LoanScheduleItem.Principal), nameof(LoanScheduleItem.Interest), nameof(LoanScheduleItem.Fee), nameof(LoanScheduleItem.PaidPrincipal), nameof(LoanScheduleItem.PaidInterest), nameof(LoanScheduleItem.PaidFee) })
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
                foreach (var money in new[] { nameof(LoanOperation.Amount), nameof(LoanOperation.Principal), nameof(LoanOperation.Interest), nameof(LoanOperation.Penalty), nameof(LoanOperation.Fee) })
                    o.Property<decimal>(money).HasPrecision(18, 2);
                o.HasIndex("LoanId", nameof(LoanOperation.No)).IsUnique();
                // Двойной платёж с одним ключом не пройдёт и при одновременных запросах
                o.HasIndex("LoanId", nameof(LoanOperation.IdempotencyKey)).IsUnique().HasFilter("\"IdempotencyKey\" IS NOT NULL");
            });
            b.Navigation(l => l.Operations).UsePropertyAccessMode(PropertyAccessMode.Field);
        });
    }
}
