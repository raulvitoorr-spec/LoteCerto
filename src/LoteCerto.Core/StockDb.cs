using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace LoteCerto.Core;

public sealed class StockDb(DbContextOptions<StockDb> options) : DbContext(options)
{
    public DbSet<StockLot> Lots => Set<StockLot>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<PickingTask> PickingTasks => Set<PickingTask>();
    public DbSet<StockReceipt> Receipts => Set<StockReceipt>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<StockLot>(lot =>
        {
            lot.ToTable("Lots", table => table.HasCheckConstraint("CK_Lots_Stock",
                "[TotalBoxes] > 0 AND [AvailableBoxes] BETWEEN 0 AND [TotalBoxes]"));
            lot.Property(x => x.Sku).HasMaxLength(32);
            lot.Property(x => x.Product).HasMaxLength(100);
            lot.Property(x => x.Batch).HasMaxLength(32);
            lot.Property(x => x.Tone).HasMaxLength(16);
            lot.Property(x => x.Caliber).HasMaxLength(16);
            lot.Property(x => x.Location).HasMaxLength(32);
            lot.Property(x => x.CreatedBy).HasMaxLength(30);
            lot.HasIndex(x => new { x.Sku, x.Batch }).IsUnique();
            lot.HasIndex(x => new { x.Sku, x.Tone, x.Caliber });
            lot.HasData(DemoLots.All);
        });
        model.Entity<Reservation>(reservation =>
        {
            reservation.ToTable("Reservations", table =>
                table.HasCheckConstraint("CK_Reservations_Boxes", "[Boxes] > 0"));
            reservation.Property(x => x.Id).ValueGeneratedNever();
            reservation.Property(x => x.OrderNumber).HasMaxLength(40);
            reservation.Property(x => x.ReservedBy).HasMaxLength(30);
            reservation.Property(x => x.CollectedBy).HasMaxLength(30);
            reservation.Property(x => x.CancelledBy).HasMaxLength(30);
            reservation.HasOne<StockLot>().WithMany().HasForeignKey(x => x.LotId);
            reservation.HasIndex(x => new { x.CreatedAt, x.Id }).IsDescending();
        });
        model.Entity<OutboxMessage>(outbox =>
        {
            outbox.ToTable("Outbox");
            outbox.Property(x => x.Id).ValueGeneratedNever();
            outbox.HasIndex(x => new { x.CreatedAt, x.Id }).HasFilter("[PublishedAt] IS NULL");
        });
        model.Entity<PickingTask>(task =>
        {
            task.ToTable("PickingTasks");
            task.Property(x => x.Id).ValueGeneratedNever();
            task.Property(x => x.Location).HasMaxLength(32);
            task.HasOne<Reservation>().WithOne().HasForeignKey<PickingTask>(x => x.Id);
        });
        model.Entity<StockReceipt>(receipt =>
        {
            receipt.ToTable("Receipts", table => table.HasCheckConstraint("CK_Receipts_Boxes", "[Boxes] > 0"));
            receipt.Property(x => x.Id).ValueGeneratedNever();
            receipt.Property(x => x.Reference).HasMaxLength(40);
            receipt.Property(x => x.ReceivedBy).HasMaxLength(30);
            receipt.HasOne<StockLot>().WithMany().HasForeignKey(x => x.LotId);
            receipt.HasIndex(x => new { x.LotId, x.CreatedAt });
        });
    }

    public static bool IsDuplicate(DbUpdateException error) =>
        error.InnerException is SqlException { Number: 2601 or 2627 };
}

public static class DemoLots
{
    public static IReadOnlyList<StockLot> All { get; } =
    [
        new() { Id = Guid.Parse("63000000-0000-4000-8000-000000000001"), Sku = "URB-9090",
            Product = "Urban Cinza 90 × 90", Batch = "LT-26041", Tone = "T02", Caliber = "C04",
            Location = "A · 02 · 03", TotalBoxes = 24, AvailableBoxes = 24 },
        new() { Id = Guid.Parse("63000000-0000-4000-8000-000000000002"), Sku = "URB-9090",
            Product = "Urban Cinza 90 × 90", Batch = "LT-26058", Tone = "T03", Caliber = "C04",
            Location = "A · 02 · 04", TotalBoxes = 36, AvailableBoxes = 36 },
        new() { Id = Guid.Parse("63000000-0000-4000-8000-000000000003"), Sku = "URB-9090",
            Product = "Urban Cinza 90 × 90", Batch = "LT-26063", Tone = "T02", Caliber = "C05",
            Location = "A · 03 · 01", TotalBoxes = 18, AvailableBoxes = 18 },
        new() { Id = Guid.Parse("63000000-0000-4000-8000-000000000004"), Sku = "ARE-6060",
            Product = "Areia Natural 60 × 60", Batch = "LT-26055", Tone = "T01", Caliber = "C03",
            Location = "B · 01 · 02", TotalBoxes = 48, AvailableBoxes = 48 },
        new() { Id = Guid.Parse("63000000-0000-4000-8000-000000000005"), Sku = "TER-3060",
            Product = "Terra Queimada 30 × 60", Batch = "LT-26072", Tone = "T04", Caliber = "C02",
            Location = "C · 04 · 01", TotalBoxes = 12, AvailableBoxes = 12 }
    ];
}

