using AlfaVovremya.Domain.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class AgentAiAction
{
    public Guid Id { get; init; }
    public required string AgentId { get; init; }
    public required string CompanyInn { get; init; }
    public required string Tool { get; init; }
    public required string Request { get; init; }
    public required string ModelVersion { get; init; }
    public required string Explanation { get; init; }
    public ProductCode Product { get; init; }
    public decimal Amount { get; init; }
    public int TermMonths { get; init; }
    public required string Purpose { get; init; }
    public DateTimeOffset ProposedAt { get; init; }
    public Guid? ApplicationId { get; set; }
    public int? Revision { get; init; }
    public string? ConfirmedBy { get; set; }
    public DateTimeOffset? ConfirmedAt { get; set; }
    public DateTimeOffset? UndoneAt { get; set; }
    public string? Result { get; set; }
    public int Level { get; set; } = 2;

    public static void Configure(EntityTypeBuilder<AgentAiAction> b)
    {
        b.ToTable("ai_actions");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.AgentId).HasMaxLength(40);
        b.Property(x => x.CompanyInn).HasMaxLength(12);
        b.Property(x => x.Tool).HasMaxLength(32);
        b.Property(x => x.Request).HasMaxLength(500);
        b.Property(x => x.Product).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Amount).HasPrecision(18, 2);
        b.Property(x => x.Purpose).HasMaxLength(200);
        b.HasIndex(x => new { x.AgentId, x.ConfirmedAt });
        b.HasIndex(x => new { x.AgentId, x.CompanyInn, x.ProposedAt });
    }
}
