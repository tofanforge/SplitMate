using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SplitMate.Domain.Entities;
using SplitMate.Infrastructure.Identity;

namespace SplitMate.Infrastructure.Persistence.Context;

public sealed class SplitMateDbContext
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>
{
    public SplitMateDbContext(
        DbContextOptions<SplitMateDbContext> options)
        : base(options)
    {
    }

    public DbSet<Group> Groups => Set<Group>();
    public DbSet<GroupMember> GroupMembers => Set<GroupMember>();
    public DbSet<Friendship> Friendships => Set<Friendship>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<ExpenseShare> ExpenseShares => Set<ExpenseShare>();
    public DbSet<Comment> Comments => Set<Comment>();
    public DbSet<Activity> Activities => Set<Activity>();
    public DbSet<ActivityRecipient> ActivityRecipients => Set<ActivityRecipient>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<PushSubscription> PushSubscriptions => Set<PushSubscription>();
    public DbSet<ExpenseAttachment> ExpenseAttachments => Set<ExpenseAttachment>();
    public DbSet<Budget> Budgets => Set<Budget>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.DisplayName)
                .HasMaxLength(100)
                .IsRequired();

            entity.Property(user => user.CreatedAtUtc)
                .IsRequired();

            entity.Property(user => user.DefaultCurrency)
                .HasMaxLength(3)
                .HasDefaultValue("USD")
                .IsRequired();

            entity.Property(user => user.UpiId).HasMaxLength(100);
        });

        builder.Entity<Group>(entity =>
        {
            entity.Property(g => g.Name).HasMaxLength(100).IsRequired();
            entity.Property(g => g.DefaultCurrency).HasMaxLength(3).IsRequired();
            entity.Property(g => g.InviteToken).HasMaxLength(64).IsRequired();
            entity.Property(g => g.DefaultSplitJson).HasMaxLength(4000);
            entity.HasIndex(g => g.InviteToken).IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(g => g.CreatedById).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<GroupMember>(entity =>
        {
            entity.HasKey(m => new { m.GroupId, m.UserId });
            entity.HasOne(m => m.Group).WithMany(g => g.Members).HasForeignKey(m => m.GroupId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(m => m.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(m => m.UserId);
        });

        builder.Entity<Friendship>(entity =>
        {
            entity.HasKey(f => new { f.UserId, f.FriendId });
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(f => f.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(f => f.FriendId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Expense>(entity =>
        {
            entity.Property(e => e.Description).HasMaxLength(200).IsRequired();
            entity.Property(e => e.Amount).HasPrecision(18, 2);
            entity.Property(e => e.Currency).HasMaxLength(3).IsRequired();
            entity.Property(e => e.Category).HasMaxLength(40).IsRequired();
            entity.Property(e => e.Notes).HasMaxLength(2000);
            entity.Property(e => e.ItemsJson);
            entity.HasOne(e => e.Group).WithMany().HasForeignKey(e => e.GroupId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.CreatedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(e => e.UpdatedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(e => new { e.GroupId, e.IsDeleted, e.Date });
            entity.HasIndex(e => new { e.Repeat, e.NextRepeatDate });
        });

        builder.Entity<ExpenseShare>(entity =>
        {
            entity.Property(s => s.PaidShare).HasPrecision(18, 2);
            entity.Property(s => s.OwedShare).HasPrecision(18, 2);
            entity.Property(s => s.SplitValue).HasPrecision(18, 4);
            entity.HasOne(s => s.Expense).WithMany(e => e.Shares).HasForeignKey(s => s.ExpenseId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(s => new { s.UserId, s.ExpenseId });
        });

        builder.Entity<ExpenseAttachment>(entity =>
        {
            entity.Property(a => a.Url).HasMaxLength(500).IsRequired();
            entity.Property(a => a.PublicId).HasMaxLength(300).IsRequired();
            entity.HasOne(a => a.Expense).WithMany(e => e.Attachments).HasForeignKey(a => a.ExpenseId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.UploadedById).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(a => a.ExpenseId);
        });

        builder.Entity<Budget>(entity =>
        {
            entity.Property(b => b.Category).HasMaxLength(40).IsRequired();
            entity.Property(b => b.Currency).HasMaxLength(3).IsRequired();
            entity.Property(b => b.Amount).HasPrecision(18, 2);
            entity.Property(b => b.LastAlertMonth).HasMaxLength(7);
            entity.HasIndex(b => new { b.UserId, b.Category }).IsUnique();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(b => b.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<PushSubscription>(entity =>
        {
            entity.Property(s => s.Endpoint).HasMaxLength(2000).IsRequired();
            entity.Property(s => s.EndpointHash).HasMaxLength(64).IsRequired();
            entity.Property(s => s.P256dh).HasMaxLength(200).IsRequired();
            entity.Property(s => s.Auth).HasMaxLength(100).IsRequired();
            entity.Property(s => s.UserAgent).HasMaxLength(300);
            entity.HasIndex(s => s.EndpointHash).IsUnique();
            entity.HasIndex(s => s.UserId);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Comment>(entity =>
        {
            entity.Property(c => c.Content).HasMaxLength(2000).IsRequired();
            entity.HasOne(c => c.Expense).WithMany(e => e.Comments).HasForeignKey(c => c.ExpenseId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Activity>(entity =>
        {
            entity.Property(a => a.Summary).HasMaxLength(500).IsRequired();
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(a => a.ActorId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<ActivityRecipient>(entity =>
        {
            entity.HasKey(r => new { r.ActivityId, r.UserId });
            entity.Property(r => r.Impact).HasPrecision(18, 2);
            entity.Property(r => r.Currency).HasMaxLength(3);
            entity.HasOne(r => r.Activity).WithMany(a => a.Recipients).HasForeignKey(r => r.ActivityId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(r => new { r.UserId, r.IsRead });
        });

        builder.Entity<RefreshToken>(entity =>
        {
            entity.Property(t => t.TokenHash).HasMaxLength(128).IsRequired();
            entity.HasIndex(t => t.TokenHash).IsUnique();
            entity.Ignore(t => t.IsActive);
            entity.HasOne<ApplicationUser>().WithMany().HasForeignKey(t => t.UserId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    /// <summary>
    /// All timestamps are stored as UTC. SQL Server's datetime2 doesn't keep the kind, so mark values
    /// read back as UTC; otherwise they serialize without a "Z" and clients show them in the wrong time zone.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    private sealed class UtcDateTimeConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
        v => v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v,
        v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    private sealed class NullableUtcDateTimeConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime?, DateTime?>(
        v => v.HasValue && v.Value.Kind == DateTimeKind.Local ? v.Value.ToUniversalTime() : v,
        v => v.HasValue ? DateTime.SpecifyKind(v.Value, DateTimeKind.Utc) : v);
}
