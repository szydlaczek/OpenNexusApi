using OpenNexus.Platform.Core.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenNexus.Modules.Directory.Domain;
using OpenNexus.Platform.Core.MultiTenancy;
using OpenNexus.Platform.Persistence;
using OpenNexus.Platform.Domain;

namespace OpenNexus.Modules.Directory.Persistence;

public sealed class DirectoryDbContext(DbContextOptions<DirectoryDbContext> options, ITenantContext tenantContext, IAuditActor? actor = null)
    : TenantDbContext(options, tenantContext, actor)
{
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<UserProfile> Users => Set<UserProfile>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<MembershipRole> MembershipRoles => Set<MembershipRole>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("directory");
        var tenant = modelBuilder.Entity<Tenant>();
        tenant.ToTable("tenants", table => table.HasCheckConstraint("CK_tenants_nonempty",
            "\"Id\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        tenant.HasKey(entity => entity.Id);
        tenant.Property(entity => entity.Name).HasMaxLength(200).IsRequired();

        var user = modelBuilder.Entity<UserProfile>();
        user.ToTable("users");
        user.HasKey(entity => entity.Id);
        user.Ignore(entity => entity.Identity);
        user.Property(entity => entity.Issuer).HasMaxLength(512).IsRequired().IsConcurrencyToken();
        user.Property(entity => entity.Subject).HasMaxLength(256).IsRequired().IsConcurrencyToken();
        user.Property(entity => entity.DisplayName).HasMaxLength(200).IsRequired();
        user.Property(entity => entity.Email).HasMaxLength(320);
        user.HasIndex(entity => new { entity.Issuer, entity.Subject }).IsUnique();

        foreach (var (type, table) in new[] { (typeof(Tenant), "tenants"), (typeof(UserProfile), "users"),
            (typeof(Role), "roles"), (typeof(Membership), "memberships") })
        {
            var root = modelBuilder.Entity(type);
            root.Property<long>("Version").IsRequired().HasDefaultValue(1L).IsConcurrencyToken();
            root.ToTable(table, config => config.HasCheckConstraint("CK_" + table + "_version", "\"Version\" > 0"));
        }

        var role = ConfigureTenantEntity(modelBuilder.Entity<Role>(), "roles");
        role.Property(entity => entity.Name).HasMaxLength(100).IsRequired();
        role.Ignore(entity => entity.Permissions);
        role.Property<string[]>("_permissions").HasColumnName("Permissions").HasColumnType("text[]").IsRequired();
        role.HasIndex(entity => new { entity.TenantId, entity.Name }).IsUnique();
        role.HasIndex(entity => entity.TenantId).IsUnique().HasFilter("\"IsOwner\" = TRUE");

        var membership = ConfigureTenantEntity(modelBuilder.Entity<Membership>(), "memberships");
        membership.Ignore(entity => entity.IsOwner);
        membership.Navigation(entity => entity.Roles).HasField("_roles").UsePropertyAccessMode(PropertyAccessMode.Field);
        membership.HasIndex(entity => new { entity.TenantId, entity.UserId }).IsUnique();
        membership.HasOne(entity => entity.User).WithMany().HasForeignKey(entity => entity.UserId).OnDelete(DeleteBehavior.Restrict);

        var assignment = ConfigureTenantEntity(modelBuilder.Entity<MembershipRole>(), "membership_roles");
        assignment.HasIndex(entity => new { entity.TenantId, entity.MembershipId, entity.RoleId }).IsUnique();
        assignment.HasOne<Membership>().WithMany(entity => entity.Roles)
            .HasForeignKey(entity => new { entity.TenantId, entity.MembershipId })
            .HasPrincipalKey(entity => new { entity.TenantId, entity.Id }).OnDelete(DeleteBehavior.Cascade);
        assignment.HasOne(entity => entity.Role).WithMany()
            .HasForeignKey(entity => new { entity.TenantId, entity.RoleId })
            .HasPrincipalKey(entity => new { entity.TenantId, entity.Id }).OnDelete(DeleteBehavior.Restrict);

        var key = ConfigureTenantEntity(modelBuilder.Entity<ApiKey>(), "api_keys");
        key.Property(e => e.Version).IsConcurrencyToken();
        key.Property(e => e.Name).HasMaxLength(200).IsRequired();
        key.Property(e => e.SecretHash).HasMaxLength(64).IsRequired();
        key.Ignore(e => e.Permissions);
        key.Property<string[]>("_permissions").HasColumnName("Permissions").HasColumnType("text[]").IsRequired();
        key.HasOne<Membership>().WithMany().HasForeignKey(e => new { e.TenantId, e.SponsorMembershipId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        key.HasIndex(e => new { e.TenantId, e.CreatedAt });
        key.ToTable("api_keys", table =>
        {
            table.HasCheckConstraint("CK_api_keys_versions", "\"Version\" > 0 AND \"CredentialVersion\" > 0");
            table.HasCheckConstraint("CK_api_keys_digest", "\"SecretHash\" ~ '^[0-9a-f]{64}$'");
        });
    }

    protected override Guid? AuditTenantId(Entity entity) => entity switch
    {
        Tenant tenant => tenant.Id,
        UserProfile => null,
        _ => base.AuditTenantId(entity)
    };

    private EntityTypeBuilder<T> ConfigureTenantEntity<T>(EntityTypeBuilder<T> entity, string tableName) where T : TenantEntity
    {
        entity.ToTable(tableName, table => table.HasCheckConstraint($"CK_{tableName}_tenant_nonempty",
            "\"TenantId\" <> '00000000-0000-0000-0000-000000000000'::uuid"));
        entity.HasKey(value => value.Id);
        entity.HasAlternateKey(value => new { value.TenantId, value.Id });
        entity.Property(value => value.TenantId).IsConcurrencyToken();
        entity.HasQueryFilter(value => value.TenantId == CurrentTenantId);
        entity.HasOne<Tenant>().WithMany().HasForeignKey(value => value.TenantId).OnDelete(DeleteBehavior.Restrict);
        return entity;
    }
}
