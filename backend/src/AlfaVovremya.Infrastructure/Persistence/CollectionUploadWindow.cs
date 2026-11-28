using Microsoft.EntityFrameworkCore;

namespace AlfaVovremya.Infrastructure.Persistence;

public sealed class CollectionUploadWindow
{
    public required string CompanyInn { get; set; }
    public int Revision { get; set; }
    public string Attempts { get; set; } = "[]";
    public string Active { get; set; } = "{}";

    internal static void Configure(ModelBuilder model)
    {
        var b = model.Entity<CollectionUploadWindow>();
        b.ToTable("collection_upload_windows");
        b.HasKey(r => r.CompanyInn);
        b.Property(r => r.Revision).IsConcurrencyToken();
    }
}
