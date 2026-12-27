using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Slottergeist.Domain;

namespace Slottergeist.Infrastructure;

public class User : IdentityUser<Guid>
{
    public bool NeedsName { get; set; }
    public string FullName { get; set; } = "";
}

public class RentalDb(DbContextOptions<RentalDb> options) : IdentityDbContext<User, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<CompanyMember> Members => Set<CompanyMember>();
    public DbSet<HallPhoto> Photos => Set<HallPhoto>();
    public DbSet<Hall> Halls => Set<Hall>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<IntegrationSettings> Integrations => Set<IntegrationSettings>();
    public DbSet<InboxMessage> Inbox => Set<InboxMessage>();
    public DbSet<OutboxMessage> Outbox => Set<OutboxMessage>();
    public DbSet<IntegrationLog> Logs => Set<IntegrationLog>();

    public Task<IntegrationSettings?> LockIntegration(Guid companyId, CancellationToken ct) =>
        Integrations.FromSqlInterpolated($"SELECT * FROM \"Integrations\" WHERE \"CompanyId\"={companyId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);

    const string Interval = """ "Start" >= 0 AND "End" <= 1440 AND "Start" < "End" """;

    static void ConfigureHall(EntityTypeBuilder<Hall> hall)
    {
        hall.Ignore(h => h.Schedule);
        hall.Ignore(h => h.Pricing);
        hall.Property(h => h.BaseRate);
        hall.ToTable(t => t.HasCheckConstraint("hall_base_rate", """ "BaseRate" BETWEEN 0 AND 10000000 """));
        hall.OwnsMany(h => h.WorkingIntervals, rows =>
        {
            rows.ToTable("WorkingIntervals", t => t.HasCheckConstraint("week_period",
                Interval + """ AND "Day" BETWEEN 0 AND 6 """));
            rows.WithOwner().HasForeignKey("HallId");
            rows.Property(x => x.Position).ValueGeneratedNever();
            rows.HasKey("HallId", "Position");
            rows.HasIndex("HallId", "Day", "Start");
        });
        hall.OwnsMany(h => h.ExceptionDays, days =>
        {
            days.ToTable("ScheduleExceptions");
            days.WithOwner().HasForeignKey("HallId");
            days.HasKey("HallId", "Date");
            days.OwnsMany(d => d.Intervals, rows =>
            {
                rows.ToTable("ScheduleExceptionIntervals", t => t.HasCheckConstraint("exception_period", Interval));
                rows.WithOwner().HasForeignKey("HallId", "Date");
                rows.Property(x => x.Position).ValueGeneratedNever();
                rows.HasKey("HallId", "Date", "Position");
            });
        });
        hall.OwnsMany(h => h.Blocks, rows =>
        {
            rows.ToTable("HallBlocks", t => t.HasCheckConstraint("block_period", Interval));
            rows.WithOwner().HasForeignKey("HallId");
            rows.Property(x => x.Position).ValueGeneratedNever();
            rows.HasKey("HallId", "Position");
            rows.HasIndex("HallId", "Date");
        });
        hall.OwnsMany(h => h.SpecialRates, rules =>
        {
            rules.ToTable("TariffRules", t => t.HasCheckConstraint("tariff_period",
                Interval + """ AND "Rate" BETWEEN 1 AND 10000000 """));
            rules.WithOwner().HasForeignKey("HallId");
            rules.Property(x => x.Position).ValueGeneratedNever();
            rules.HasKey("HallId", "Position");
            rules.OwnsMany(r => r.Days, days =>
            {
                days.ToTable("TariffRuleDays", t => t.HasCheckConstraint("tariff_day", """ "Day" BETWEEN 0 AND 6 """));
                days.WithOwner().HasForeignKey("HallId", "RulePosition");
                days.Property(x => x.Day).ValueGeneratedNever();
                days.HasKey("HallId", "RulePosition", "Day");
            });
        });
        hall.OwnsMany(h => h.DurationRules, rules =>
        {
            rules.ToTable("DurationPricingRules", t => t.HasCheckConstraint("duration_threshold",
                """ "Minutes" BETWEEN 60 AND 1440 AND "Minutes" % 30 = 0 AND "Percent" BETWEEN 1 AND 99 """));
            rules.WithOwner().HasForeignKey("HallId");
            rules.Property(x => x.Position);
            rules.Property(x => x.Minutes).ValueGeneratedNever();
            rules.HasKey("HallId", "Minutes");
        });
    }

    static void ConfigureQuoteAndHistory(EntityTypeBuilder<Booking> booking)
    {
        booking.Ignore(b => b.Price);
        booking.Ignore(b => b.History);
        booking.Property(b => b.Total);
        booking.Property(b => b.DurationMinutes);
        booking.Property(b => b.DiscountPercent);
        booking.ToTable(t => t.HasCheckConstraint("booking_quote", """
            "Total" >= 0 AND (("DurationMinutes" IS NULL AND "DiscountPercent" IS NULL)
            OR ("DurationMinutes" IS NOT NULL AND "DiscountPercent" IS NOT NULL
            AND "DurationMinutes" BETWEEN 60 AND 1440 AND "DiscountPercent" BETWEEN 1 AND 99))
            """));
        booking.OwnsMany(b => b.PriceItems, rows =>
        {
            rows.ToTable("BookingPriceItems", t => t.HasCheckConstraint("item_period",
                Interval + """ AND "Rate" > 0 AND "Amount" >= 0 """));
            rows.WithOwner().HasForeignKey("BookingId");
            rows.Property(x => x.Position).ValueGeneratedNever();
            rows.HasKey("BookingId", "Position");
            rows.HasIndex(x => x.Name);
        });
        booking.OwnsMany(b => b.Entries, rows =>
        {
            rows.ToTable("BookingHistory", t => t.HasCheckConstraint("event_time", """ "TickRemainder" BETWEEN 0 AND 9 """));
            rows.WithOwner().HasForeignKey("BookingId");
            rows.Property(x => x.Position).ValueGeneratedNever();
            rows.HasKey("BookingId", "Position");
            rows.HasIndex(x => new { x.Action, x.At });
            rows.HasIndex(x => new { x.HallId, x.At });
        });
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        base.OnModelCreating(m);
        m.HasPostgresExtension("btree_gist");
        m.Entity<User>().HasIndex(x => x.PhoneNumber).IsUnique();
        m.Entity<Company>().ToTable(t => t.HasCheckConstraint("company_moscow", "\"Zone\" = 'Europe/Moscow'"));
        m.Entity<Company>().HasIndex(x => x.Slug).IsUnique();
        m.Entity<CompanyMember>().HasKey(x => new { x.UserId, x.CompanyId });
        m.Entity<CompanyMember>().HasOne<User>().WithMany().HasForeignKey(x => x.UserId);
        var hall = m.Entity<Hall>();
        hall.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
        hall.HasAlternateKey(x => new { x.CompanyId, x.Id });
        hall.Property(x => x.Version).IsConcurrencyToken();
        var photo = m.Entity<HallPhoto>();
        photo.HasKey(x => new { x.CompanyId, x.Id });
        photo.HasOne<Company>().WithMany().HasForeignKey(x => x.CompanyId);
        hall.HasOne<HallPhoto>().WithMany().HasForeignKey(x => new { x.CompanyId, x.PhotoId }).OnDelete(DeleteBehavior.Restrict);
        ConfigureHall(hall);
        var b = m.Entity<Booking>();
        b.HasOne(x => x.Hall).WithMany().HasForeignKey(x => new { x.CompanyId, x.HallId })
            .HasPrincipalKey(x => new { x.CompanyId, x.Id });
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.CompanyId, x.Start });
        b.HasIndex(x => new { x.UserId, x.Start });
        b.Property(x => x.Version).IsConcurrencyToken();
        b.Property(x => x.Status).HasConversion<string>();
        b.ToTable(t => t.HasCheckConstraint("booking_period", "\"End\" > \"Start\" AND \"Status\" IN ('Confirmed','Cancelled')"));
        ConfigureQuoteAndHistory(b);
        m.Entity<IntegrationSettings>().HasKey(x => x.CompanyId);
        m.Entity<IntegrationSettings>().HasIndex(x => x.KeyHash).IsUnique();
        m.Entity<InboxMessage>().HasKey(x => new { x.CompanyId, x.EventId });
        m.Entity<OutboxMessage>().Property(x => x.LeaseId).IsConcurrencyToken();
        m.Entity<OutboxMessage>().HasIndex(x => new { x.CompanyId, x.LeaseUntil }).HasFilter("\"LeaseUntil\" IS NOT NULL");
        m.Entity<OutboxMessage>().HasIndex(x => x.Next).HasFilter("\"Sent\" IS NULL AND NOT \"Superseded\"");
        m.Entity<OutboxMessage>().HasIndex(x => new { x.CompanyId, x.BookingId, x.BookingVersion })
            .HasFilter("\"Sent\" IS NULL AND NOT \"Superseded\"");
        m.Entity<IntegrationLog>().HasIndex(x => new { x.CompanyId, x.EventId, x.Id });
        m.Entity<IntegrationLog>().HasIndex(x => new { x.CompanyId, x.At });
        foreach (var type in new[] { typeof(IntegrationSettings), typeof(InboxMessage), typeof(OutboxMessage), typeof(IntegrationLog) })
            m.Entity(type).HasOne(typeof(Company)).WithMany().HasForeignKey("CompanyId");
    }
}
