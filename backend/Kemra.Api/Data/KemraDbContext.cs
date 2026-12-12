using Kemra.Api.Models;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Data;

/// <summary>
/// EF Core model for the current Kemra schema: catalog, inventory, orders, banners and
/// the admin Identity tables. This file defines schema and constraints only; migrations
/// live under Data/Migrations/ and are not applied here.
/// </summary>
public sealed class KemraDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, int>
{
    /// <summary>Maximum length for a marketing collection description.</summary>
    public const int CollectionDescriptionMaxLength = 4000;
    public const int CategoryDescriptionMaxLength = 4000;

    public KemraDbContext(DbContextOptions<KemraDbContext> options)
        : base(options)
    {
    }

    public DbSet<Audience> Audiences => Set<Audience>();

    public DbSet<Category> Categories => Set<Category>();

    public DbSet<Collection> Collections => Set<Collection>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<ProductCollection> ProductCollections => Set<ProductCollection>();

    public DbSet<ProductOptionGroup> ProductOptionGroups => Set<ProductOptionGroup>();

    public DbSet<ProductOptionValue> ProductOptionValues => Set<ProductOptionValue>();

    public DbSet<Variant> Variants => Set<Variant>();

    public DbSet<VariantOptionValue> VariantOptionValues => Set<VariantOptionValue>();

    public DbSet<MediaAsset> MediaAssets => Set<MediaAsset>();

    public DbSet<ProductImage> ProductImages => Set<ProductImage>();

    public DbSet<Banner> Banners => Set<Banner>();

    public DbSet<Inventory> Inventories => Set<Inventory>();

    public DbSet<InventoryMovement> InventoryMovements => Set<InventoryMovement>();

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderCustomerSnapshot> OrderCustomerSnapshots => Set<OrderCustomerSnapshot>();

    public DbSet<OrderItem> OrderItems => Set<OrderItem>();

    public DbSet<OrderEvent> OrderEvents => Set<OrderEvent>();

    public DbSet<StoreSettings> StoreSettings => Set<StoreSettings>();

    public DbSet<Discount> Discounts => Set<Discount>();

    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    public DbSet<JournalSourceEvent> JournalSourceEvents => Set<JournalSourceEvent>();

    public DbSet<Customer> Customers => Set<Customer>();

    public DbSet<CustomerContact> CustomerContacts => Set<CustomerContact>();

    public DbSet<CustomerAddress> CustomerAddresses => Set<CustomerAddress>();

    public DbSet<ContactChallenge> ContactChallenges => Set<ContactChallenge>();

    public DbSet<Supplier> Suppliers => Set<Supplier>();

    public DbSet<SupplierContact> SupplierContacts => Set<SupplierContact>();

    public DbSet<SupplierAddress> SupplierAddresses => Set<SupplierAddress>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ConfigureAdminUsers(modelBuilder);
        ConfigureAudiences(modelBuilder);
        ConfigureCategories(modelBuilder);
        ConfigureCollections(modelBuilder);
        ConfigureProducts(modelBuilder);
        ConfigureProductCollections(modelBuilder);
        ConfigureOptionGroups(modelBuilder);
        ConfigureOptionValues(modelBuilder);
        ConfigureVariants(modelBuilder);
        ConfigureVariantOptionValues(modelBuilder);
        ConfigureMediaAssets(modelBuilder);
        ConfigureProductImages(modelBuilder);
        ConfigureBanners(modelBuilder);
        ConfigureInventory(modelBuilder);
        ConfigureInventoryMovements(modelBuilder);
        ConfigureOrders(modelBuilder);
        ConfigureOrderCustomerSnapshots(modelBuilder);
        ConfigureOrderItems(modelBuilder);
        ConfigureOrderEvents(modelBuilder);
        ConfigureStoreSettings(modelBuilder);
        ConfigureDiscounts(modelBuilder);
        ConfigureAuditLogs(modelBuilder);
        ConfigureOutboxMessages(modelBuilder);
        ConfigureJournalSourceEvents(modelBuilder);
        ConfigureCustomers(modelBuilder);
        ConfigureCustomerContacts(modelBuilder);
        ConfigureCustomerAddresses(modelBuilder);
        ConfigureContactChallenges(modelBuilder);
        ConfigureSuppliers(modelBuilder);
        ConfigureSupplierContacts(modelBuilder);
        ConfigureSupplierAddresses(modelBuilder);
    }

    // PH02 Batch 4 lifecycle columns on AspNetUsers. The matching EF migration (columns,
    // IsEnabled default true, self-referencing Restrict FKs for the actor fields) is a
    // separately reviewed/approved follow-up and is intentionally not created here.
    private static void ConfigureAdminUsers(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ApplicationUser>(entity =>
        {
            entity.Property(user => user.IsEnabled).IsRequired().HasDefaultValue(true);

            // Self-referencing actor FKs (PH02 Batch 4), FK-only (no navigation properties).
            // Restrict prevents deleting an admin who is recorded as actor for other accounts
            // and avoids SQL Server multiple-cascade-path errors with three FKs to one table.
            entity.HasOne<ApplicationUser>().WithMany()
                .HasForeignKey(user => user.CreatedByAdminUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany()
                .HasForeignKey(user => user.DisabledByAdminUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<ApplicationUser>().WithMany()
                .HasForeignKey(user => user.EnabledByAdminUserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureAudiences(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Audience>(entity =>
        {
            entity.ToTable("Audiences");
            entity.HasKey(audience => audience.Id);
            entity.Property(audience => audience.Id).UseIdentityColumn();
            entity.Property(audience => audience.Code).IsRequired().HasMaxLength(32);
            entity.Property(audience => audience.Label).IsRequired().HasMaxLength(128);

            entity.HasIndex(audience => audience.Code).IsUnique();

            entity.HasData(
                new Audience { Id = AudienceIds.Men, Code = "Men", Label = "Men" },
                new Audience { Id = AudienceIds.Women, Code = "Women", Label = "Women" },
                new Audience { Id = AudienceIds.Children, Code = "Children", Label = "Children" },
                new Audience { Id = AudienceIds.Unisex, Code = "Unisex", Label = "Unisex" },
                new Audience { Id = AudienceIds.NotSpecified, Code = "NotSpecified", Label = "Not specified" });
        });
    }

    private static void ConfigureCategories(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Category>(entity =>
        {
            entity.ToTable("Categories", table =>
            {
                table.HasCheckConstraint("CK_Categories_Position", "[Position] >= 0");
                table.HasCheckConstraint("CK_Categories_ParentId_NotSelf", "[ParentId] IS NULL OR [ParentId] <> [Id]");
            });
            entity.HasKey(category => category.Id);
            entity.Property(category => category.Id).UseIdentityColumn();
            entity.Property(category => category.RowVersion).IsRowVersion();
            entity.Property(category => category.Slug).IsRequired().HasMaxLength(128);
            entity.Property(category => category.Name).IsRequired().HasMaxLength(128);
            entity.Property(category => category.Description).HasMaxLength(CategoryDescriptionMaxLength);

            entity.HasIndex(category => category.Slug).IsUnique();
            entity.HasIndex(category => category.ParentId);

            entity.HasOne(category => category.Parent)
                .WithMany(category => category.Children)
                .HasForeignKey(category => category.ParentId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(category => category.ImageMediaAssetId);

            entity.HasOne(category => category.Image)
                .WithMany()
                .HasForeignKey(category => category.ImageMediaAssetId)
                .OnDelete(DeleteBehavior.Restrict);

        });
    }

    private static void ConfigureCollections(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Collection>(entity =>
        {
            entity.ToTable("Collections", table =>
            {
                table.HasCheckConstraint("CK_Collections_Position", "[Position] >= 0");
            });
            entity.HasKey(collection => collection.Id);
            entity.Property(collection => collection.Id).UseIdentityColumn();
            entity.Property(collection => collection.RowVersion).IsRowVersion();
            entity.Property(collection => collection.Slug).IsRequired().HasMaxLength(128);
            entity.Property(collection => collection.Name).IsRequired().HasMaxLength(128);
            entity.Property(collection => collection.Description).HasMaxLength(CollectionDescriptionMaxLength);

            entity.HasIndex(collection => collection.Slug).IsUnique();

            entity.HasIndex(collection => collection.ImageMediaAssetId);

            entity.HasOne(collection => collection.Image)
                .WithMany()
                .HasForeignKey(collection => collection.ImageMediaAssetId)
                .OnDelete(DeleteBehavior.Restrict);

        });
    }

    private static void ConfigureProducts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(entity =>
        {
            entity.ToTable("Products", table =>
            {
                table.HasCheckConstraint("CK_Products_Price", "[Price] >= 0");
                table.HasCheckConstraint("CK_Products_CompareAtPrice", "[CompareAtPrice] IS NULL OR [CompareAtPrice] >= 0");
                table.HasCheckConstraint("CK_Products_CostPerItem", "[CostPerItem] IS NULL OR [CostPerItem] >= 0");
                table.HasCheckConstraint("CK_Products_PublicationStatus", "[PublicationStatus] IN ('draft', 'published', 'archived')");
            });
            entity.HasKey(product => product.Id);
            entity.Property(product => product.Id).UseIdentityColumn();
            entity.Property(product => product.AudienceId).HasDefaultValue(AudienceIds.NotSpecified);
            entity.Property(product => product.Title).IsRequired().HasMaxLength(256);
            entity.Property(product => product.Description).HasMaxLength(4000);
            entity.Property(product => product.Brand).HasMaxLength(128);
            entity.Property(product => product.SeoTitle).HasMaxLength(256);
            entity.Property(product => product.SeoDescription).HasMaxLength(4000);
            entity.Property(product => product.SeoHandle).HasMaxLength(256);
            entity.Property(product => product.PublicationStatus).IsRequired().HasMaxLength(32).HasDefaultValue("draft");
            entity.Property(product => product.Tags).HasMaxLength(2000);
            entity.Property(product => product.Source).HasMaxLength(64);
            entity.Property(product => product.SourceKey).HasMaxLength(128);

            entity.Property(product => product.Price).HasColumnType("decimal(18,2)");
            entity.Property(product => product.CompareAtPrice).HasColumnType("decimal(18,2)");
            entity.Property(product => product.CostPerItem).HasColumnType("decimal(18,2)");

            entity.Property(product => product.RowVersion).IsRowVersion();

            entity.HasIndex(product => product.SeoHandle)
                .IsUnique()
                .HasFilter("[SeoHandle] IS NOT NULL AND [SeoHandle] <> ''");
            entity.HasIndex(product => new { product.Source, product.SourceKey })
                .IsUnique()
                .HasFilter("[Source] IS NOT NULL AND [SourceKey] IS NOT NULL");
            entity.HasIndex(product => product.CategoryId);
            entity.HasIndex(product => product.AudienceId);
            entity.HasIndex(product => product.PublicationStatus);

            // Optional category: a null CategoryId is a valid uncategorized product.
            // When set, the foreign key still references an existing category and
            // deletion of a referenced category is restricted.
            entity.HasOne(product => product.Category)
                .WithMany(category => category.Products)
                .HasForeignKey(product => product.CategoryId)
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(product => product.Audience)
                .WithMany(audience => audience.Products)
                .HasForeignKey(product => product.AudienceId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureProductCollections(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProductCollection>(entity =>
        {
            entity.ToTable("ProductCollections");
            entity.HasKey(link => new { link.ProductId, link.CollectionId });

            entity.HasOne(link => link.Product)
                .WithMany(product => product.ProductCollections)
                .HasForeignKey(link => link.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(link => link.Collection)
                .WithMany(collection => collection.ProductCollections)
                .HasForeignKey(link => link.CollectionId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(link => link.CollectionId);
        });
    }

    private static void ConfigureOptionGroups(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProductOptionGroup>(entity =>
        {
            entity.ToTable("ProductOptionGroups", table =>
            {
                table.HasCheckConstraint("CK_ProductOptionGroups_Position", "[Position] >= 0");
            });
            entity.HasKey(group => group.Id);
            entity.Property(group => group.Id).UseIdentityColumn();
            entity.Property(group => group.Key).IsRequired().HasMaxLength(64);
            entity.Property(group => group.Label).IsRequired().HasMaxLength(128);

            // Key is unique inside one product, not globally.
            entity.HasIndex(group => new { group.ProductId, group.Key }).IsUnique();

            // ProductOptionValue targets (ProductId, Id) through HasPrincipalKey below.
            // That call creates the required alternate key (and its unique index), so no
            // separate duplicate HasIndex for the same columns is configured here.

            entity.HasOne(group => group.Product)
                .WithMany(product => product.OptionGroups)
                .HasForeignKey(group => group.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureOptionValues(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProductOptionValue>(entity =>
        {
            entity.ToTable("ProductOptionValues", table =>
            {
                table.HasCheckConstraint("CK_ProductOptionValues_Position", "[Position] >= 0");
            });
            entity.HasKey(value => value.Id);
            entity.Property(value => value.Id).UseIdentityColumn();
            entity.Property(value => value.Value).IsRequired().HasMaxLength(128);
            entity.Property(value => value.Label).IsRequired().HasMaxLength(128);
            entity.Property(value => value.Swatch).HasMaxLength(32);

            entity.HasIndex(value => new { value.ProductId, value.GroupId, value.Value }).IsUnique();

            // VariantOptionValue targets (ProductId, GroupId, Id) through HasPrincipalKey.
            // That call creates the required alternate key, so a separate unique index on
            // the same columns would only duplicate it.

            entity.HasOne(value => value.Group)
                .WithMany(group => group.Values)
                .HasForeignKey(value => new { value.ProductId, value.GroupId })
                .HasPrincipalKey(group => new { group.ProductId, group.Id })
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureVariants(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Variant>(entity =>
        {
            entity.ToTable("Variants", table =>
            {
                table.HasCheckConstraint("CK_Variants_Price", "[Price] >= 0");
                table.HasCheckConstraint("CK_Variants_CompareAtPrice", "[CompareAtPrice] IS NULL OR [CompareAtPrice] >= 0");
                table.HasCheckConstraint("CK_Variants_CostPerItem", "[CostPerItem] IS NULL OR [CostPerItem] >= 0");
                table.HasCheckConstraint("CK_Variants_OptionsKey_NotEmpty", "[OptionsKey] <> ''");
            });
            entity.HasKey(variant => variant.Id);
            entity.Property(variant => variant.Id).UseIdentityColumn();
            entity.Property(variant => variant.RowVersion).IsRowVersion();
            entity.Property(variant => variant.Sku).HasMaxLength(128);
            entity.Property(variant => variant.Barcode).HasMaxLength(128);
            entity.Property(variant => variant.Price).HasColumnType("decimal(18,2)");
            entity.Property(variant => variant.CompareAtPrice).HasColumnType("decimal(18,2)");
            entity.Property(variant => variant.CostPerItem).HasColumnType("decimal(18,2)");
            entity.Property(variant => variant.OptionsKey).IsRequired().HasMaxLength(1024);
            entity.Property(variant => variant.OptionsHash).IsRequired().HasMaxLength(64).IsFixedLength();

            // The hash is computed by the application from stable group/value ids.
            // The database enforces that no product gets the same combination twice.
            entity.HasIndex(variant => new { variant.ProductId, variant.OptionsHash }).IsUnique();

            // VariantOptionValue targets (ProductId, Id) through HasPrincipalKey below.
            // EF Core creates the alternate key from that relationship; an explicit unique
            // index on the same columns would be a duplicate.

            entity.HasIndex(variant => variant.Sku)
                .IsUnique()
                .HasFilter("[Sku] IS NOT NULL AND [Sku] <> ''");
            entity.HasIndex(variant => variant.Barcode)
                .IsUnique()
                .HasFilter("[Barcode] IS NOT NULL AND [Barcode] <> ''");
            entity.HasIndex(variant => variant.ProductId);

            entity.HasOne(variant => variant.Product)
                .WithMany(product => product.Variants)
                .HasForeignKey(variant => variant.ProductId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureVariantOptionValues(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<VariantOptionValue>(entity =>
        {
            entity.ToTable("VariantOptionValues");

            // Primary key itself prevents two values from the same group in one Variant.
            entity.HasKey(selection => new { selection.VariantId, selection.GroupId });

            entity.HasOne(selection => selection.Variant)
                .WithMany(variant => variant.OptionValues)
                .HasForeignKey(selection => new { selection.ProductId, selection.VariantId })
                .HasPrincipalKey(variant => new { variant.ProductId, variant.Id })
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(selection => selection.OptionValue)
                .WithMany()
                .HasForeignKey(selection => new { selection.ProductId, selection.GroupId, selection.OptionValueId })
                .HasPrincipalKey(value => new { value.ProductId, value.GroupId, value.Id })
                // Restrict avoids a second cascade path from Product through option groups.
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(selection => new { selection.ProductId, selection.VariantId });
        });
    }

    private static void ConfigureMediaAssets(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MediaAsset>(entity =>
        {
            entity.ToTable("MediaAssets", table =>
            {
                table.HasCheckConstraint("CK_MediaAssets_Bytes", "[Bytes] >= 0");
                table.HasCheckConstraint("CK_MediaAssets_Kind", "[Kind] IN ('Image', 'Video')");
                table.HasCheckConstraint("CK_MediaAssets_Width", "[Width] IS NULL OR [Width] > 0");
                table.HasCheckConstraint("CK_MediaAssets_Height", "[Height] IS NULL OR [Height] > 0");
            });
            entity.HasKey(media => media.Id);
            entity.Property(media => media.Id).UseIdentityColumn();
            entity.Property(media => media.StorageProvider).IsRequired().HasMaxLength(64);
            entity.Property(media => media.StorageKey).IsRequired().HasMaxLength(256);
            entity.Property(media => media.Url).IsRequired().HasMaxLength(2048);
            entity.Property(media => media.Kind).IsRequired().HasMaxLength(16);
            entity.Property(media => media.MimeType).IsRequired().HasMaxLength(128);
            entity.Property(media => media.Checksum).IsRequired().HasMaxLength(128);
            entity.Property(media => media.AltText).HasMaxLength(256);

            entity.HasIndex(media => new { media.StorageProvider, media.StorageKey }).IsUnique();
        });
    }

    private static void ConfigureProductImages(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ProductImage>(entity =>
        {
            entity.ToTable("ProductImages", table =>
            {
                table.HasCheckConstraint("CK_ProductImages_Position", "[Position] >= 0");
            });
            entity.HasKey(image => image.Id);
            entity.Property(image => image.Id).UseIdentityColumn();
            entity.Property(image => image.AltText).HasMaxLength(256);

            entity.HasIndex(image => new { image.ProductId, image.Position }).IsUnique();
            entity.HasIndex(image => new { image.ProductId, image.MediaAssetId }).IsUnique();

            entity.HasOne(image => image.Product)
                .WithMany(product => product.Images)
                .HasForeignKey(image => image.ProductId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(image => image.MediaAsset)
                .WithMany(media => media.ProductImages)
                .HasForeignKey(image => image.MediaAssetId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureBanners(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Banner>(entity =>
        {
            entity.ToTable("Banners", table =>
            {
                table.HasCheckConstraint("CK_Banners_Position", "[Position] >= 0");
                table.HasCheckConstraint(
                    "CK_Banners_Destination_NotBoth",
                    "[CategoryId] IS NULL OR [CollectionId] IS NULL");
                table.HasCheckConstraint(
                    "CK_Banners_Poster_NotPrimary",
                    "[PosterMediaAssetId] IS NULL OR [PosterMediaAssetId] <> [MediaAssetId]");
                table.HasCheckConstraint(
                    "CK_Banners_ContentAlignment",
                    "[ContentAlignment] IN ('left', 'center', 'right')");
                table.HasCheckConstraint(
                    "CK_Banners_OverlayOpacity",
                    "[OverlayOpacity] BETWEEN 0 AND 100");
                table.HasCheckConstraint(
                    "CK_Banners_Schedule_Window",
                    "[EndsAt] IS NULL OR [StartsAt] IS NULL OR [EndsAt] >= [StartsAt]");
            });

            // A CHECK here cannot read MediaAssets.Kind. Service validation must ensure
            // that a poster is an image and is compatible with the primary media type.
            entity.HasKey(banner => banner.Id);
            entity.Property(banner => banner.Id).UseIdentityColumn();
            entity.Property(banner => banner.Title).HasMaxLength(256);
            entity.Property(banner => banner.Subtitle).HasMaxLength(1000);
            entity.Property(banner => banner.Eyebrow).HasMaxLength(60);
            entity.Property(banner => banner.CtaLabel).HasMaxLength(64);
            entity.Property(banner => banner.CtaLink).HasMaxLength(256);
            entity.Property(banner => banner.AltText).HasMaxLength(160);
            entity.Property(banner => banner.MediaAssetId).IsRequired();
            entity.Property(banner => banner.PosterMediaAssetId);
            entity.Property(banner => banner.CategoryId);
            entity.Property(banner => banner.CollectionId);
            entity.Property(banner => banner.Position).IsRequired();
            entity.Property(banner => banner.IsVisible).IsRequired().HasDefaultValue(false);
            entity.Property(banner => banner.ShowEyebrow).IsRequired().HasDefaultValue(true);
            entity.Property(banner => banner.ShowTitle).IsRequired().HasDefaultValue(true);
            entity.Property(banner => banner.ShowDescription).IsRequired().HasDefaultValue(true);
            entity.Property(banner => banner.ShowButton).IsRequired().HasDefaultValue(true);
            entity.Property(banner => banner.ContentAlignment).IsRequired().HasMaxLength(16).HasDefaultValue("left");
            entity.Property(banner => banner.OverlayOpacity).IsRequired().HasDefaultValue(48);
            entity.Property(banner => banner.RowVersion).IsRowVersion();
            entity.Property(banner => banner.CreatedAt).IsRequired().HasDefaultValueSql("SYSUTCDATETIME()");
            entity.Property(banner => banner.UpdatedAt).IsRequired().HasDefaultValueSql("SYSUTCDATETIME()");

            entity.HasIndex(banner => banner.MediaAssetId)
                .HasDatabaseName("IX_Banners_MediaAssetId");
            entity.HasIndex(banner => banner.PosterMediaAssetId)
                .HasDatabaseName("IX_Banners_PosterMediaAssetId");
            entity.HasIndex(banner => banner.CategoryId)
                .HasDatabaseName("IX_Banners_CategoryId");
            entity.HasIndex(banner => banner.CollectionId)
                .HasDatabaseName("IX_Banners_CollectionId");
            entity.HasIndex(banner => new { banner.IsVisible, banner.Position })
                .HasDatabaseName("IX_Banners_IsVisible_Position");
            entity.HasIndex(banner => new { banner.IsVisible, banner.StartsAt, banner.EndsAt })
                .HasDatabaseName("IX_Banners_Visibility_Window");

            entity.HasOne(banner => banner.MediaAsset)
                .WithMany()
                .HasForeignKey(banner => banner.MediaAssetId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(banner => banner.PosterMediaAsset)
                .WithMany()
                .HasForeignKey(banner => banner.PosterMediaAssetId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(banner => banner.Category)
                .WithMany()
                .HasForeignKey(banner => banner.CategoryId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(banner => banner.Collection)
                .WithMany()
                .HasForeignKey(banner => banner.CollectionId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureInventory(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Inventory>(entity =>
        {
            entity.ToTable("Inventory", table =>
            {
                table.HasCheckConstraint("CK_Inventory_OnHand_NonNegative", "[OnHand] >= 0");
                table.HasCheckConstraint("CK_Inventory_Reserved_NonNegative", "[Reserved] >= 0");
                table.HasCheckConstraint("CK_Inventory_Reserved_NotExceedOnHand", "[Reserved] <= [OnHand]");
            });
            entity.HasKey(stock => stock.Id);
            entity.Property(stock => stock.Id).UseIdentityColumn();
            entity.Property(stock => stock.ProductId).IsRequired();
            entity.Property(stock => stock.VariantId);
            entity.Property(stock => stock.OnHand).IsRequired();
            entity.Property(stock => stock.Reserved).IsRequired();
            entity.Property(stock => stock.UpdatedAt).IsRequired();
            entity.Property(stock => stock.RowVersion).IsRowVersion();

            // Exactly one product-level row when the product has no variants.
            entity.HasIndex(stock => stock.ProductId)
                .IsUnique()
                .HasFilter("[VariantId] IS NULL")
                .HasDatabaseName("IX_Inventory_ProductId_ProductLevel");

            // Exactly one variant-level row per variant of a product.
            entity.HasIndex(stock => new { stock.ProductId, stock.VariantId })
                .IsUnique()
                .HasFilter("[VariantId] IS NOT NULL")
                .HasDatabaseName("IX_Inventory_ProductId_VariantId_VariantLevel");

            entity.HasOne(stock => stock.Product)
                .WithMany()
                .HasForeignKey(stock => stock.ProductId)
                .OnDelete(DeleteBehavior.Restrict);

            // VariantId is nullable: when present it must belong to the same product.
            entity.HasOne(stock => stock.Variant)
                .WithMany()
                .HasForeignKey(stock => new { stock.ProductId, stock.VariantId })
                .HasPrincipalKey(variant => new { variant.ProductId, variant.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureInventoryMovements(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InventoryMovement>(entity =>
        {
            entity.ToTable("InventoryMovements");
            entity.HasKey(movement => movement.Id);
            entity.Property(movement => movement.Id).UseIdentityColumn();
            entity.Property(movement => movement.InventoryId).IsRequired();
            entity.Property(movement => movement.OnHandBefore).IsRequired();
            entity.Property(movement => movement.OnHandAfter).IsRequired();
            entity.Property(movement => movement.ReservedBefore).IsRequired();
            entity.Property(movement => movement.ReservedAfter).IsRequired();
            entity.Property(movement => movement.Reason).IsRequired().HasMaxLength(32);
            entity.Property(movement => movement.Note).HasMaxLength(2000);
            entity.Property(movement => movement.BatchId);
            entity.Property(movement => movement.OrderId);
            entity.Property(movement => movement.UserId);
            entity.Property(movement => movement.CreatedAt).IsRequired();

            entity.HasIndex(movement => new { movement.BatchId, movement.InventoryId })
                .IsUnique()
                .HasFilter("[BatchId] IS NOT NULL")
                .HasDatabaseName("IX_InventoryMovements_BatchId_InventoryId");

            entity.HasIndex(movement => movement.OrderId)
                .HasDatabaseName("IX_InventoryMovements_OrderId");

            entity.HasIndex(movement => movement.UserId)
                .HasDatabaseName("IX_InventoryMovements_UserId");

            entity.HasOne(movement => movement.Inventory)
                .WithMany(stock => stock.Movements)
                .HasForeignKey(movement => movement.InventoryId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(movement => movement.Order)
                .WithMany()
                .HasForeignKey(movement => movement.OrderId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(movement => movement.User)
                .WithMany()
                .HasForeignKey(movement => movement.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureOrders(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Order>(entity =>
        {
            entity.ToTable("Orders", table =>
            {
                table.HasCheckConstraint("CK_Orders_Subtotal_NonNegative", "[Subtotal] >= 0");
                table.HasCheckConstraint("CK_Orders_DiscountAmount_NonNegative", "[DiscountAmount] >= 0");
                table.HasCheckConstraint("CK_Orders_ShippingAmount_NonNegative", "[ShippingAmount] >= 0");
                table.HasCheckConstraint("CK_Orders_TaxAmount_NonNegative", "[TaxAmount] >= 0");
                table.HasCheckConstraint("CK_Orders_TotalAmount_NonNegative", "[TotalAmount] >= 0");
                table.HasCheckConstraint("CK_Orders_OrderStatus", "[OrderStatus] IN ('New', 'Confirmed', 'Cancelled')");
                table.HasCheckConstraint("CK_Orders_PaymentStatus", "[PaymentStatus] IN ('Pending', 'Paid')");
                table.HasCheckConstraint(
                    "CK_Orders_FulfillmentStatus",
                    "[FulfillmentStatus] IN ('Unfulfilled', 'Preparing', 'Shipped', 'Delivered')");
            });
            entity.HasKey(order => order.Id);
            entity.Property(order => order.Id).UseIdentityColumn();
            entity.Property(order => order.OrderNumber).IsRequired().HasMaxLength(32);
            entity.Property(order => order.CurrencyCode).IsRequired().HasMaxLength(3).IsFixedLength();
            entity.Property(order => order.Subtotal).HasColumnType("decimal(18,2)");
            entity.Property(order => order.DiscountAmount).HasColumnType("decimal(18,2)");
            entity.Property(order => order.DiscountCodeSnapshot).HasMaxLength(20);
            entity.Property(order => order.ShippingAmount).HasColumnType("decimal(18,2)");
            entity.Property(order => order.TaxAmount).HasColumnType("decimal(18,2)");
            entity.Property(order => order.TotalAmount).HasColumnType("decimal(18,2)");
            entity.Property(order => order.OrderStatus).IsRequired().HasMaxLength(32);
            entity.Property(order => order.PaymentStatus).IsRequired().HasMaxLength(32);
            entity.Property(order => order.FulfillmentStatus).IsRequired().HasMaxLength(32);
            entity.Property(order => order.IdempotencyKey).IsRequired().HasMaxLength(128);
            entity.Property(order => order.RequestHash).IsRequired().HasMaxLength(64).IsFixedLength();
            entity.Property(order => order.CreatedAt).IsRequired();
            entity.Property(order => order.UpdatedAt).IsRequired();
            entity.Property(order => order.RowVersion).IsRowVersion();

            entity.HasIndex(order => order.OrderNumber)
                .IsUnique()
                .HasDatabaseName("IX_Orders_OrderNumber");
            entity.HasIndex(order => order.IdempotencyKey)
                .IsUnique()
                .HasDatabaseName("IX_Orders_IdempotencyKey");
            entity.HasIndex(order => order.DiscountId)
                .HasDatabaseName("IX_Orders_DiscountId");
            entity.HasIndex(order => order.CreatedAt)
                .HasDatabaseName("IX_Orders_CreatedAt");
            entity.HasOne(order => order.Discount)
                .WithMany()
                .HasForeignKey(order => order.DiscountId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(order => order.Customer)
                .WithMany(customer => customer.Orders)
                .HasForeignKey(order => order.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(order => new { order.CustomerId, order.CreatedAt })
                .HasDatabaseName("IX_Orders_CustomerId_CreatedAt");
        });
    }

    private static void ConfigureOrderCustomerSnapshots(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OrderCustomerSnapshot>(entity =>
        {
            entity.ToTable("OrderCustomerSnapshots");
            entity.HasKey(snapshot => snapshot.OrderId);

            // The key is supplied by Orders, not generated by SQL Server.
            entity.Property(snapshot => snapshot.OrderId).ValueGeneratedNever();
            entity.Property(snapshot => snapshot.FullName).IsRequired().HasMaxLength(256);
            entity.Property(snapshot => snapshot.Phone).IsRequired().HasMaxLength(64);
            entity.Property(snapshot => snapshot.Email).HasMaxLength(256);
            entity.Property(snapshot => snapshot.AddressLine1).IsRequired().HasMaxLength(256);
            entity.Property(snapshot => snapshot.AddressLine2).HasMaxLength(256);
            entity.Property(snapshot => snapshot.City).IsRequired().HasMaxLength(128);
            entity.Property(snapshot => snapshot.Region).HasMaxLength(128);
            entity.Property(snapshot => snapshot.PostalCode).HasMaxLength(32);
            entity.Property(snapshot => snapshot.Country).IsRequired().HasMaxLength(128);
            entity.Property(snapshot => snapshot.Notes).HasMaxLength(2000);

            entity.HasOne(snapshot => snapshot.Order)
                .WithOne(order => order.CustomerSnapshot)
                .HasForeignKey<OrderCustomerSnapshot>(snapshot => snapshot.OrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureOrderItems(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OrderItem>(entity =>
        {
            entity.ToTable("OrderItems", table =>
            {
                table.HasCheckConstraint("CK_OrderItems_Quantity_Positive", "[Quantity] > 0");
                table.HasCheckConstraint("CK_OrderItems_UnitPriceSnapshot_NonNegative", "[UnitPriceSnapshot] >= 0");
                table.HasCheckConstraint("CK_OrderItems_DiscountAmountSnapshot_NonNegative", "[DiscountAmountSnapshot] >= 0");
                table.HasCheckConstraint("CK_OrderItems_LineTotalSnapshot_NonNegative", "[LineTotalSnapshot] >= 0");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).UseIdentityColumn();
            entity.Property(item => item.OrderId).IsRequired();
            entity.Property(item => item.ProductId).IsRequired();
            entity.Property(item => item.VariantId);
            entity.Property(item => item.ProductNameSnapshot).IsRequired().HasMaxLength(256);
            entity.Property(item => item.BrandSnapshot).HasMaxLength(128);
            entity.Property(item => item.SkuSnapshot).HasMaxLength(128);
            entity.Property(item => item.OptionsSnapshot).IsRequired().HasMaxLength(1024);
            entity.Property(item => item.ImageUrlSnapshot).HasMaxLength(2048);
            entity.Property(item => item.ImageAltTextSnapshot).HasMaxLength(256);
            entity.Property(item => item.UnitPriceSnapshot).HasColumnType("decimal(18,2)");
            entity.Property(item => item.Quantity).IsRequired();
            entity.Property(item => item.DiscountAmountSnapshot).HasColumnType("decimal(18,2)");
            entity.Property(item => item.LineTotalSnapshot).HasColumnType("decimal(18,2)");

            entity.HasIndex(item => item.OrderId).HasDatabaseName("IX_OrderItems_OrderId");

            entity.HasOne(item => item.Order)
                .WithMany(order => order.Items)
                .HasForeignKey(item => item.OrderId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(item => item.Product)
                .WithMany()
                .HasForeignKey(item => item.ProductId)
                .OnDelete(DeleteBehavior.Restrict);

            // A variant must belong to the same product recorded on the line.
            entity.HasOne(item => item.Variant)
                .WithMany()
                .HasForeignKey(item => new { item.ProductId, item.VariantId })
                .HasPrincipalKey(variant => new { variant.ProductId, variant.Id })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureOrderEvents(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OrderEvent>(entity =>
        {
            entity.ToTable("OrderEvents");
            entity.HasKey(orderEvent => orderEvent.Id);
            entity.Property(orderEvent => orderEvent.Id).UseIdentityColumn();
            entity.Property(orderEvent => orderEvent.OrderId).IsRequired();
            entity.Property(orderEvent => orderEvent.EventType).IsRequired().HasMaxLength(64);
            entity.Property(orderEvent => orderEvent.PreviousValue).HasMaxLength(64);
            entity.Property(orderEvent => orderEvent.NewValue).HasMaxLength(64);
            entity.Property(orderEvent => orderEvent.Reason).HasMaxLength(128);
            entity.Property(orderEvent => orderEvent.Note).HasMaxLength(2000);
            entity.Property(orderEvent => orderEvent.OccurredAt).IsRequired();

            entity.HasIndex(orderEvent => orderEvent.OrderId).HasDatabaseName("IX_OrderEvents_OrderId");

            entity.HasOne(orderEvent => orderEvent.Order)
                .WithMany(order => order.Events)
                .HasForeignKey(orderEvent => orderEvent.OrderId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureStoreSettings(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StoreSettings>(entity =>
        {
            entity.ToTable("StoreSettings", table =>
            {
                table.HasCheckConstraint("CK_StoreSettings_Singleton", "[Id] = 1");
                table.HasCheckConstraint(
                    "CK_StoreSettings_LowStockThreshold",
                    "[LowStockThreshold] BETWEEN 1 AND 999");
            });
            entity.HasKey(storeSettings => storeSettings.Id);
            entity.Property(storeSettings => storeSettings.Id).ValueGeneratedNever();
            entity.Property(storeSettings => storeSettings.RowVersion).IsRowVersion();
            entity.Property(storeSettings => storeSettings.DefaultCurrencyCode)
                .IsRequired()
                .HasMaxLength(3)
                .IsFixedLength()
                .HasDefaultValue("EGP");
            entity.Property(storeSettings => storeSettings.LowStockThreshold)
                .IsRequired()
                .HasDefaultValue(4);
            entity.Property(storeSettings => storeSettings.SupportEmail).IsRequired().HasMaxLength(256);
            entity.Property(storeSettings => storeSettings.FooterDescription).HasMaxLength(220);
            entity.Property(storeSettings => storeSettings.InstagramUrl).HasMaxLength(2048);
            entity.Property(storeSettings => storeSettings.FacebookUrl).HasMaxLength(2048);
            entity.Property(storeSettings => storeSettings.WhatsAppUrl).HasMaxLength(2048);
            entity.Property(storeSettings => storeSettings.TikTokUrl).HasMaxLength(2048);
        });
    }

    private static void ConfigureDiscounts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Discount>(entity =>
        {
            entity.ToTable("Discounts", table =>
            {
                table.HasCheckConstraint("CK_Discounts_Code_Length", "LEN([Code]) BETWEEN 3 AND 20");
                table.HasCheckConstraint("CK_Discounts_Type", "[DiscountType] IN ('percentage', 'fixed')");
                table.HasCheckConstraint("CK_Discounts_Value_Positive", "[Value] > 0");
                table.HasCheckConstraint(
                    "CK_Discounts_Percentage_Max",
                    "[DiscountType] <> 'percentage' OR [Value] <= 100");
                table.HasCheckConstraint(
                    "CK_Discounts_MinimumSubtotal_NonNegative",
                    "[MinimumSubtotal] >= 0");
                table.HasCheckConstraint(
                    "CK_Discounts_Date_Order",
                    "[EndsAt] IS NULL OR [StartsAt] IS NULL OR [EndsAt] >= [StartsAt]");
                table.HasCheckConstraint("CK_Discounts_UsageCount_NonNegative", "[UsageCount] >= 0");
                table.HasCheckConstraint(
                    "CK_Discounts_MaxUsageCount_Positive",
                    "[MaxUsageCount] IS NULL OR [MaxUsageCount] >= 1");
            });
            entity.HasKey(discount => discount.Id);
            entity.Property(discount => discount.Id).UseIdentityColumn();
            entity.Property(discount => discount.RowVersion).IsRowVersion();
            entity.Property(discount => discount.Code).IsRequired().HasMaxLength(20);
            entity.Property(discount => discount.DiscountType).IsRequired().HasMaxLength(16);
            entity.Property(discount => discount.Value).HasColumnType("decimal(18,2)");
            entity.Property(discount => discount.MinimumSubtotal)
                .HasColumnType("decimal(18,2)")
                .HasDefaultValue(0m);
            entity.Property(discount => discount.StartsAt).HasColumnType("date");
            entity.Property(discount => discount.EndsAt).HasColumnType("date");
            entity.Property(discount => discount.IsActive).IsRequired().HasDefaultValue(true);
            entity.Property(discount => discount.UsageCount).IsRequired().HasDefaultValue(0);
            entity.Property(discount => discount.MaxUsageCount);

            entity.HasIndex(discount => discount.Code)
                .IsUnique()
                .HasDatabaseName("IX_Discounts_Code");
        });
    }

    private static void ConfigureAuditLogs(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("AuditLogs", table =>
            {
                table.HasCheckConstraint("CK_AuditLogs_ActorKind", "[ActorKind] IN ('Admin', 'System', 'Worker', 'Guest', 'Customer')");
                table.HasCheckConstraint(
                    "CK_AuditLogs_ActorCompatibility",
                    "(([ActorKind] = 'Admin' AND [AdminUserId] IS NOT NULL AND [CustomerId] IS NULL) "
                    + "OR ([ActorKind] = 'Customer' AND [CustomerId] IS NOT NULL AND [AdminUserId] IS NULL) "
                    + "OR ([ActorKind] IN ('System', 'Worker', 'Guest') AND [AdminUserId] IS NULL AND [CustomerId] IS NULL))");
            });
            entity.HasKey(log => log.Id);
            entity.Property(log => log.Id).UseIdentityColumn();
            entity.Property(log => log.ActorKind).IsRequired().HasMaxLength(20);
            entity.Property(log => log.Action).IsRequired().HasMaxLength(100);
            entity.Property(log => log.EntityType).IsRequired().HasMaxLength(100);
            entity.Property(log => log.EntityId).IsRequired().HasMaxLength(64);
            entity.Property(log => log.Reason).HasMaxLength(500);
            entity.Property(log => log.CorrelationId).IsRequired();
            entity.Property(log => log.OccurredAt).IsRequired();

            entity.HasOne(log => log.AdminUser)
                .WithMany()
                .HasForeignKey(log => log.AdminUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(log => log.SourceOutboxMessage)
                .WithMany()
                .HasForeignKey(log => log.SourceOutboxMessageId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(log => log.SourceOutboxMessageId)
                .IsUnique()
                .HasFilter("[SourceOutboxMessageId] IS NOT NULL")
                .HasDatabaseName("IX_AuditLogs_SourceOutboxMessageId");
            entity.HasIndex(log => new { log.EntityType, log.EntityId, log.OccurredAt })
                .HasDatabaseName("IX_AuditLogs_Entity");
            entity.HasIndex(log => log.CorrelationId)
                .HasDatabaseName("IX_AuditLogs_CorrelationId");
            entity.HasIndex(log => new { log.ActorKind, log.AdminUserId, log.OccurredAt })
                .HasDatabaseName("IX_AuditLogs_Actor");
            entity.HasIndex(log => new { log.CustomerId, log.OccurredAt })
                .HasDatabaseName("IX_AuditLogs_Customer");
        });
    }

    private static void ConfigureOutboxMessages(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("OutboxMessages", table =>
            {
                table.HasCheckConstraint("CK_OutboxMessages_Attempts_NonNegative", "[Attempts] >= 0");
            });
            entity.HasKey(message => message.Id);
            entity.Property(message => message.Id).UseIdentityColumn();
            entity.Property(message => message.AggregateType).IsRequired().HasMaxLength(100);
            entity.Property(message => message.AggregateId).IsRequired().HasMaxLength(64);
            entity.Property(message => message.EventType).IsRequired().HasMaxLength(100);
            entity.Property(message => message.PayloadJson).IsRequired();
            entity.Property(message => message.CorrelationId).IsRequired();
            entity.Property(message => message.IdempotencyKey).IsRequired().HasMaxLength(200);
            entity.Property(message => message.Status).IsRequired().HasMaxLength(20);
            entity.Property(message => message.Attempts).IsRequired().HasDefaultValue(0);
            entity.Property(message => message.LastErrorCode).HasMaxLength(100);
            entity.Property(message => message.CreatedAt).IsRequired();
            entity.Property(message => message.RowVersion).IsRowVersion();

            entity.HasIndex(message => message.IdempotencyKey)
                .IsUnique()
                .HasDatabaseName("IX_OutboxMessages_IdempotencyKey");
            entity.HasIndex(message => new { message.AggregateType, message.AggregateId, message.AggregateSequence })
                .IsUnique()
                .HasFilter("[AggregateSequence] IS NOT NULL")
                .HasDatabaseName("IX_OutboxMessages_Aggregate_Sequence");
            entity.HasIndex(message => new { message.Status, message.NextRetryAt, message.LeaseExpiresAt })
                .HasDatabaseName("IX_OutboxMessages_Polling");
        });
    }

    private static void ConfigureJournalSourceEvents(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<JournalSourceEvent>(entity =>
        {
            entity.ToTable("JournalSourceEvents", table =>
            {
                table.HasCheckConstraint("CK_JournalSourceEvents_Attempts_NonNegative", "[Attempts] >= 0");
            });
            entity.HasKey(sourceEvent => sourceEvent.Id);
            entity.Property(sourceEvent => sourceEvent.Id).UseIdentityColumn();
            entity.Property(sourceEvent => sourceEvent.SourceType).IsRequired().HasMaxLength(100);
            entity.Property(sourceEvent => sourceEvent.SourceId).IsRequired().HasMaxLength(64);
            entity.Property(sourceEvent => sourceEvent.EventType).IsRequired().HasMaxLength(100);
            entity.Property(sourceEvent => sourceEvent.PostingRuleCode).IsRequired().HasMaxLength(100);
            entity.Property(sourceEvent => sourceEvent.SequenceNo).IsRequired();
            entity.Property(sourceEvent => sourceEvent.Status).IsRequired().HasMaxLength(20);
            entity.Property(sourceEvent => sourceEvent.Attempts).IsRequired().HasDefaultValue(0);
            entity.Property(sourceEvent => sourceEvent.LastErrorCode).HasMaxLength(100);
            entity.Property(sourceEvent => sourceEvent.CorrelationId).IsRequired();
            entity.Property(sourceEvent => sourceEvent.CreatedAt).IsRequired();
            entity.Property(sourceEvent => sourceEvent.RowVersion).IsRowVersion();

            entity.HasIndex(sourceEvent => new
                {
                    sourceEvent.SourceType,
                    sourceEvent.SourceId,
                    sourceEvent.EventType,
                    sourceEvent.PostingRuleCode,
                    sourceEvent.SequenceNo,
                })
                .IsUnique()
                .HasDatabaseName("IX_JournalSourceEvents_SourceIdentity");
            entity.HasIndex(sourceEvent => sourceEvent.JournalId)
                .IsUnique()
                .HasFilter("[JournalId] IS NOT NULL")
                .HasDatabaseName("IX_JournalSourceEvents_JournalId");
        });
    }

    // Batch 1 party master data. Additive only: no changes to AuditLog CHECK
    // constraints, snapshots, or historical money columns. Collation is the
    // database default (exact target collation verification is gate D9).
    private static void ConfigureCustomers(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.ToTable("Customers", table =>
            {
                table.HasCheckConstraint("CK_Customers_Status", "[Status] IN ('Active', 'Disabled')");
            });
            entity.HasKey(customer => customer.Id);
            entity.Property(customer => customer.Id).UseIdentityColumn();
            entity.Property(customer => customer.DisplayName).IsRequired().HasMaxLength(200);
            entity.Property(customer => customer.Status).IsRequired().HasMaxLength(20).HasDefaultValue("Active");
            entity.Property(customer => customer.CreatedAt).IsRequired();
            entity.Property(customer => customer.UpdatedAt).IsRequired();
            entity.Property(customer => customer.RowVersion).IsRowVersion();
            entity.HasIndex(customer => customer.Status).HasDatabaseName("IX_Customers_Status");
            entity.HasIndex(customer => customer.CreatedAt).HasDatabaseName("IX_Customers_CreatedAt");
        });
    }

    private static void ConfigureCustomerContacts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CustomerContact>(entity =>
        {
            entity.ToTable("CustomerContacts", table =>
            {
                table.HasCheckConstraint("CK_CustomerContacts_Channel", "[Channel] IN ('Email', 'Phone')");
                table.HasCheckConstraint(
                    "CK_CustomerContacts_VerificationStatus",
                    "[VerificationStatus] IN ('Unverified', 'Verified', 'Revoked')");
                table.HasCheckConstraint(
                    "CK_CustomerContacts_Status", "[Status] IN ('Active', 'Revoked')");
            });
            entity.HasKey(contact => contact.Id);
            entity.Property(contact => contact.Id).UseIdentityColumn();
            entity.Property(contact => contact.Channel).IsRequired().HasMaxLength(20);
            entity.Property(contact => contact.Label).HasMaxLength(50);
            entity.Property(contact => contact.DisplayValue).IsRequired().HasMaxLength(256);
            entity.Property(contact => contact.NormalizedValue).IsRequired().HasMaxLength(256);
            entity.Property(contact => contact.IsPrimary).IsRequired().HasDefaultValue(false);
            entity.Property(contact => contact.VerificationStatus).IsRequired().HasMaxLength(20).HasDefaultValue("Unverified");
            entity.Property(contact => contact.Status).IsRequired().HasMaxLength(20).HasDefaultValue("Active");
            entity.Property(contact => contact.CreatedAt).IsRequired();
            entity.Property(contact => contact.UpdatedAt).IsRequired();
            entity.Property(contact => contact.RowVersion).IsRowVersion();
            entity.HasOne(contact => contact.Customer)
                .WithMany(customer => customer.Contacts)
                .HasForeignKey(contact => contact.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(contact => new { contact.CustomerId, contact.Channel })
                .HasDatabaseName("IX_CustomerContacts_Customer_Channel");
            entity.HasIndex(contact => contact.NormalizedValue)
                .HasDatabaseName("IX_CustomerContacts_NormalizedValue");
            entity.HasIndex(contact => new { contact.CustomerId, contact.Channel })
                .IsUnique()
                .HasFilter("[IsPrimary] = 1 AND [Status] = 'Active'")
                .HasDatabaseName("UQ_CustomerContacts_PrimaryPerChannel");
            entity.HasIndex(contact => contact.NormalizedValue)
                .IsUnique()
                .HasFilter("[Channel] = 'Email' AND [VerificationStatus] = 'Verified' AND [Status] = 'Active'")
                .HasDatabaseName("UQ_CustomerContacts_VerifiedEmail");
        });
    }

    private static void ConfigureCustomerAddresses(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CustomerAddress>(entity =>
        {
            entity.ToTable("CustomerAddresses", table =>
            {
                table.HasCheckConstraint(
                    "CK_CustomerAddresses_Kind", "[Kind] IN ('Shipping', 'Billing')");
            });
            entity.HasKey(address => address.Id);
            entity.Property(address => address.Id).UseIdentityColumn();
            entity.Property(address => address.Kind).IsRequired().HasMaxLength(20);
            entity.Property(address => address.AddressLine1).IsRequired().HasMaxLength(256);
            entity.Property(address => address.AddressLine2).HasMaxLength(256);
            entity.Property(address => address.City).IsRequired().HasMaxLength(128);
            entity.Property(address => address.Region).HasMaxLength(128);
            entity.Property(address => address.PostalCode).HasMaxLength(32);
            entity.Property(address => address.Country).IsRequired().HasMaxLength(128);
            entity.Property(address => address.IsDefault).IsRequired().HasDefaultValue(false);
            entity.Property(address => address.CreatedAt).IsRequired();
            entity.Property(address => address.UpdatedAt).IsRequired();
            entity.Property(address => address.RowVersion).IsRowVersion();
            entity.HasOne(address => address.Customer)
                .WithMany(customer => customer.Addresses)
                .HasForeignKey(address => address.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(address => new { address.CustomerId, address.Kind })
                .HasDatabaseName("IX_CustomerAddresses_Customer_Kind");
            entity.HasIndex(address => new { address.CustomerId, address.Kind })
                .IsUnique()
                .HasFilter("[IsDefault] = 1")
                .HasDatabaseName("UQ_CustomerAddresses_DefaultPerKind");
        });
    }

    private static void ConfigureContactChallenges(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ContactChallenge>(entity =>
        {
            entity.ToTable("ContactChallenges", table =>
            {
                table.HasCheckConstraint(
                    "CK_ContactChallenges_Purpose",
                    "[Purpose] IN ('VerifyContact', 'GuestOrderLink', 'AccountRecovery')");
                table.HasCheckConstraint(
                    "CK_ContactChallenges_Channel", "[Channel] IN ('Email', 'Phone')");
                table.HasCheckConstraint("CK_ContactChallenges_Attempts_NonNegative", "[Attempts] >= 0");
            });
            entity.HasKey(challenge => challenge.Id);
            entity.Property(challenge => challenge.Id).UseIdentityColumn();
            entity.Property(challenge => challenge.PublicId).IsRequired();
            entity.Property(challenge => challenge.Purpose).IsRequired().HasMaxLength(30);
            entity.Property(challenge => challenge.Channel).IsRequired().HasMaxLength(20);
            entity.Property(challenge => challenge.DestinationNormalized).IsRequired().HasMaxLength(256);
            entity.Property(challenge => challenge.CodeSalt).IsRequired().HasMaxLength(128);
            entity.Property(challenge => challenge.CodeHash).IsRequired().HasMaxLength(128);
            entity.Property(challenge => challenge.Attempts).IsRequired().HasDefaultValue(0);
            entity.Property(challenge => challenge.CreatedAt).IsRequired();
            entity.Property(challenge => challenge.RowVersion).IsRowVersion();
            entity.HasOne(challenge => challenge.Customer)
                .WithMany(customer => customer.Challenges)
                .HasForeignKey(challenge => challenge.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(challenge => challenge.CustomerContact)
                .WithMany(contact => contact.Challenges)
                .HasForeignKey(challenge => challenge.CustomerContactId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(challenge => challenge.Order)
                .WithMany()
                .HasForeignKey(challenge => challenge.OrderId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(challenge => challenge.IssuedByAdminUser)
                .WithMany()
                .HasForeignKey(challenge => challenge.IssuedByAdminUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(challenge => challenge.CompletedByAdminUser)
                .WithMany()
                .HasForeignKey(challenge => challenge.CompletedByAdminUserId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(challenge => challenge.PublicId)
                .IsUnique()
                .HasDatabaseName("IX_ContactChallenges_PublicId");
            entity.HasIndex(challenge => new { challenge.CustomerId, challenge.Purpose, challenge.CreatedAt })
                .HasDatabaseName("IX_ContactChallenges_Customer_Purpose");
            entity.HasIndex(challenge => new { challenge.DestinationNormalized, challenge.CreatedAt })
                .HasDatabaseName("IX_ContactChallenges_Destination");
            entity.HasIndex(challenge => challenge.OrderId)
                .HasDatabaseName("IX_ContactChallenges_OrderId");
        });
    }

    private static void ConfigureSuppliers(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Supplier>(entity =>
        {
            entity.ToTable("Suppliers", table =>
            {
                table.HasCheckConstraint(
                    "CK_Suppliers_PaymentTermsDays_NonNegative",
                    "[PaymentTermsDays] IS NULL OR [PaymentTermsDays] >= 0");
            });
            entity.HasKey(supplier => supplier.Id);
            entity.Property(supplier => supplier.Id).UseIdentityColumn();
            entity.Property(supplier => supplier.Code).IsRequired().HasMaxLength(50);
            entity.Property(supplier => supplier.LegalName).IsRequired().HasMaxLength(200);
            entity.Property(supplier => supplier.DisplayName).HasMaxLength(200);
            entity.Property(supplier => supplier.TaxReference).HasMaxLength(50);
            entity.Property(supplier => supplier.PaymentTermsText).HasMaxLength(200);
            entity.Property(supplier => supplier.IsActive).IsRequired().HasDefaultValue(true);
            entity.Property(supplier => supplier.CreatedAt).IsRequired();
            entity.Property(supplier => supplier.UpdatedAt).IsRequired();
            entity.Property(supplier => supplier.RowVersion).IsRowVersion();
            entity.HasIndex(supplier => supplier.Code)
                .IsUnique()
                .HasDatabaseName("IX_Suppliers_Code");
            entity.HasIndex(supplier => new { supplier.IsActive, supplier.LegalName })
                .HasDatabaseName("IX_Suppliers_IsActive_LegalName");
        });
    }

    private static void ConfigureSupplierContacts(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SupplierContact>(entity =>
        {
            entity.ToTable("SupplierContacts", table =>
            {
                table.HasCheckConstraint(
                    "CK_SupplierContacts_Kind",
                    "[Kind] IS NULL OR [Kind] IN ('Primary', 'Finance', 'Operations')");
                table.HasCheckConstraint(
                    "CK_SupplierContacts_AtLeastOneChannel",
                    "[Email] IS NOT NULL OR [Phone] IS NOT NULL");
            });
            entity.HasKey(contact => contact.Id);
            entity.Property(contact => contact.Id).UseIdentityColumn();
            entity.Property(contact => contact.Kind).HasMaxLength(20);
            entity.Property(contact => contact.Name).IsRequired().HasMaxLength(200);
            entity.Property(contact => contact.Email).HasMaxLength(256);
            entity.Property(contact => contact.Phone).HasMaxLength(64);
            entity.Property(contact => contact.CreatedAt).IsRequired();
            entity.Property(contact => contact.UpdatedAt).IsRequired();
            entity.HasOne(contact => contact.Supplier)
                .WithMany(supplier => supplier.Contacts)
                .HasForeignKey(contact => contact.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(contact => contact.SupplierId)
                .HasDatabaseName("IX_SupplierContacts_SupplierId");
        });
    }

    private static void ConfigureSupplierAddresses(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<SupplierAddress>(entity =>
        {
            entity.ToTable("SupplierAddresses", table =>
            {
                table.HasCheckConstraint(
                    "CK_SupplierAddresses_Kind",
                    "[Kind] IN ('Billing', 'Shipping', 'Registered')");
            });
            entity.HasKey(address => address.Id);
            entity.Property(address => address.Id).UseIdentityColumn();
            entity.Property(address => address.Kind).IsRequired().HasMaxLength(20);
            entity.Property(address => address.AddressLine1).IsRequired().HasMaxLength(256);
            entity.Property(address => address.AddressLine2).HasMaxLength(256);
            entity.Property(address => address.City).IsRequired().HasMaxLength(128);
            entity.Property(address => address.Region).HasMaxLength(128);
            entity.Property(address => address.PostalCode).HasMaxLength(32);
            entity.Property(address => address.Country).IsRequired().HasMaxLength(128);
            entity.Property(address => address.CreatedAt).IsRequired();
            entity.Property(address => address.UpdatedAt).IsRequired();
            entity.HasOne(address => address.Supplier)
                .WithMany(supplier => supplier.Addresses)
                .HasForeignKey(address => address.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(address => new { address.SupplierId, address.Kind })
                .HasDatabaseName("IX_SupplierAddresses_Supplier_Kind");
        });
    }
}
