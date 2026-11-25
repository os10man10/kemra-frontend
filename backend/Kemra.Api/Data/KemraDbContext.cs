using Kemra.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Kemra.Api.Data;

/// <summary>
/// EF Core model for the first catalog slice. This file defines schema and constraints only;
/// it never opens a connection and no migration is created in this step.
/// </summary>
public sealed class KemraDbContext : DbContext
{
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

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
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
            });
            entity.HasKey(category => category.Id);
            entity.Property(category => category.Id).UseIdentityColumn();
            entity.Property(category => category.Slug).IsRequired().HasMaxLength(128);
            entity.Property(category => category.Name).IsRequired().HasMaxLength(128);

            entity.HasIndex(category => category.Slug).IsUnique();
            entity.HasIndex(category => category.ParentId);

            entity.HasOne(category => category.Parent)
                .WithMany(category => category.Children)
                .HasForeignKey(category => category.ParentId)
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
            entity.Property(collection => collection.Slug).IsRequired().HasMaxLength(128);
            entity.Property(collection => collection.Name).IsRequired().HasMaxLength(128);

            entity.HasIndex(collection => collection.Slug).IsUnique();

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

            entity.HasOne(product => product.Category)
                .WithMany(category => category.Products)
                .HasForeignKey(product => product.CategoryId)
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
}
