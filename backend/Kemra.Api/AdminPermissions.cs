namespace Kemra.Api;

/// <summary>
/// Permission catalog for fine-grained admin authorization (PH02). Permissions are carried as
/// claims of type <see cref="ClaimType"/> (populated from role claims in storage). Read and
/// write permissions are separate for every module: GET/HEAD endpoints require the module read
/// permission, all other methods require the module write (orders: update) permission. The Owner
/// role bypasses permission checks by design in <see cref="PermissionAuthorizationHandler"/>;
/// every other admin principal needs the exact permission for the operation it calls (a
/// write-only principal cannot read, and vice versa).
/// </summary>
public static class AdminPermissions
{
    /// <summary>Claim type that carries a granted permission value.</summary>
    public const string ClaimType = "permission";

    public const string CatalogRead = "catalog.read";
    public const string CatalogWrite = "catalog.write";
    public const string OrdersRead = "orders.read";
    public const string OrdersUpdate = "orders.update";
    public const string DiscountsRead = "discounts.read";
    public const string DiscountsWrite = "discounts.write";
    public const string BannersRead = "banners.read";
    public const string BannersWrite = "banners.write";
    public const string MediaRead = "media.read";
    public const string MediaWrite = "media.write";
    public const string StoreSettingsRead = "settings.read";
    public const string StoreSettingsWrite = "settings.write";
    public const string CustomersRead = "customers.read";
    public const string CustomersWrite = "customers.write";
    public const string SuppliersRead = "suppliers.read";
    public const string SuppliersWrite = "suppliers.write";

    // Backwards-compatible aliases for each module's write/update permission.
    public const string Catalog = CatalogWrite;
    public const string Orders = OrdersUpdate;
    public const string Discounts = DiscountsWrite;
    public const string Banners = BannersWrite;
    public const string Media = MediaWrite;
    public const string StoreSettings = StoreSettingsWrite;

    public static IReadOnlyList<string> All { get; } =
    [
        CatalogRead,
        CatalogWrite,
        OrdersRead,
        OrdersUpdate,
        DiscountsRead,
        DiscountsWrite,
        BannersRead,
        BannersWrite,
        MediaRead,
        MediaWrite,
        StoreSettingsRead,
        StoreSettingsWrite,
        CustomersRead,
        CustomersWrite,
        SuppliersRead,
        SuppliersWrite,
    ];
}
