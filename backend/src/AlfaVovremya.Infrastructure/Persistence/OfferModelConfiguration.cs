using AlfaVovremya.Domain.Offers;
using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

/// <summary>Таблицы предложений банка (J1).</summary>
internal static class OfferModelConfiguration
{
    public const string OpenOfferIndex = "ux_bank_offers_open";

    public static void Apply(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BankOffer>(b =>
        {
            b.ToTable("bank_offers");
            b.HasKey(o => o.Id);
            b.Property(o => o.Id).ValueGeneratedNever();
            b.Property(o => o.CompanyInn).HasMaxLength(12);
            b.Property(o => o.Product).HasConversion<string>().HasMaxLength(20);
            b.Property(o => o.Trigger).HasConversion<string>().HasMaxLength(20);
            b.Property(o => o.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(o => o.Channel).HasConversion<string>().HasMaxLength(20);
            b.Property(o => o.CollateralType).HasConversion<string>().HasMaxLength(20);
            foreach (var money in new[] { nameof(BankOffer.Amount), nameof(BankOffer.MonthlyPayment) }) b.Property<decimal>(money).HasPrecision(18, 2);
            b.Property(o => o.CollateralValue).HasPrecision(18, 2);
            b.Property(o => o.Rate).HasPrecision(9, 6);
            b.Property(o => o.Priority).HasPrecision(5, 1);
            b.Property(o => o.AgentId).HasMaxLength(40);
            b.Property(o => o.SentBy).HasMaxLength(100);
            b.Property(o => o.DismissReason).HasMaxLength(200);
            b.Property(o => o.PolicyVersion).HasMaxLength(40);
            b.Property(o => o.ModelVersion).HasMaxLength(60);
            AppDbContext.JsonColumn(b.Property(o => o.Reasons)!);
            AppDbContext.JsonColumn(b.Property(o => o.Internal)!);
            b.Property(o => o.Version).IsRowVersion();
            b.Ignore(o => o.IsOpen);
            b.HasIndex(o => new { o.CompanyInn, o.Product }, OpenOfferIndex).IsUnique().HasFilter("\"Status\" IN ('New', 'Sent', 'Viewed')");
            b.HasIndex(o => new { o.Status, o.Priority });
            b.HasIndex(o => o.ApplicationId).HasFilter("\"ApplicationId\" IS NOT NULL");
            b.HasIndex(o => o.AgentId).HasFilter("\"AgentId\" IS NOT NULL");
        });
        modelBuilder.Entity<OfferPreference>(b =>
        {
            b.ToTable("offer_preferences");
            b.HasKey(p => p.CompanyInn);
            b.Property(p => p.CompanyInn).HasMaxLength(12);
        });
        modelBuilder.Entity<OfferCampaign>(b =>
        {
            b.ToTable("offer_campaigns");
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).ValueGeneratedNever();
            b.Property(c => c.Name).HasMaxLength(100);
            b.Property(c => c.Product).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.Trigger).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.Status).HasConversion<string>().HasMaxLength(20);
            b.Property(c => c.MinPriority).HasPrecision(5, 1);
            b.Property(c => c.CreatedBy).HasMaxLength(100);
        });
    }
}
