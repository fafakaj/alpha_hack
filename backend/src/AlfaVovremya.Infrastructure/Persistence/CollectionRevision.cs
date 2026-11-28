using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

// Each accepted command commits its snapshot and its idempotency receipt in one immutable row.
public sealed class CollectionRevision
{
    public Guid DossierId { get; set; }
    public int Revision { get; set; }
    public required string CompanyInn { get; set; }
    public Guid MandateId { get; set; }
    public required string AgentId { get; set; }
    public required string Status { get; set; }
    public required string Actor { get; set; }
    public required string OperationKey { get; set; }
    public required string Fingerprint { get; set; }
    public required string Snapshot { get; set; }
    public DateTimeOffset At { get; set; }
    public DateTimeOffset? ReminderAt { get; set; }

    internal static void Configure(ModelBuilder model)
    {
        var b = model.Entity<CollectionRevision>();
        b.ToTable("collection_revisions");
        b.HasKey(x => new { x.DossierId, x.Revision });
        b.HasIndex(x => new { x.Actor, x.OperationKey }).IsUnique();
        b.HasIndex(x => new { x.CompanyInn, x.DossierId });
        b.HasIndex(x => new { x.AgentId, x.Status });
        b.HasIndex(x => x.ReminderAt);
    }
}
