# تصميم بيانات باك إند Kemra

**الحالة:** تصميم معتمد مبدئيًا؛ شريحة الكتالوج (11 جدولًا) وشريحة المخزون (`Inventory` و`InventoryMovements`) وشريحة مخطط الطلبات (`Orders`, `OrderCustomerSnapshots`, `OrderItems`, `OrderEvents`) وشريحة Identity السبعة لحسابات الأدمن وشريحة `Banners` (جدول واحد) وشريحة `StoreSettings` (جدول واحد) وشريحة `Discounts` (جدول واحد) منفّذة كنماذج EF Core و13 migration مصدرية، أي 27 جدولًا؛ وبقية الجداول غير منفذة. تحقّق في 4 ديسمبر 2026 أن سجل `KemraDev` يحتوي الـ10 migrations السابقة حتى `20261203131857_AddCategoryCollectionMedia`؛ migration وصف القسم `20261204153714_AddCategoryDescription` جديدة ولم تُطبّق بعد. تحديث لاحق: بلغت الـmigrations المصدرية 13 وآخرها `20261209130000_ExpandBannersForHeroContent`، وفحص قراءة فقط أكد تطبيقها 13/13 على `KemraDev`.
**التقنية:** C# / ASP.NET Core Web API / SQL Server / Entity Framework Core  
**العملة الافتراضية:** EGP، مع حفظ كود العملة في كل طلب  
**آخر تحديث:** 26 نوفمبر 2026

**تحقق Migrations:** طُبقت الـ10 migrations كاملة على قاعدة LocalDB مؤقتة وفريدة لاختبار التكامل، ثم حُذفت القاعدة والـinstance. قُرئ سجل `KemraDev` فقط وتأكد أن الـ10 migrations مطبقة؛ لم تُجرَ أي كتابة على القاعدة خلال هذا التحقق.

هذا الملف يشرح نموذج البيانات المقترح لمتجر Kemra. بُنيت منه شريحة الكتالوج (11 جدولًا) وشريحة المخزون (جدولان) وشريحة مخطط الطلبات (4 جداول) وشريحة Identity السبعة وشريحة `Banners` (جدول واحد) وشريحة `StoreSettings` (جدول واحد) وشريحة `Discounts` (جدول واحد) في `backend/Kemra.Api/Data/KemraDbContext.cs`، مع migrations مصدرية في `backend/Kemra.Api/Data/Migrations/20261125170935_InitialCatalog.cs` و`backend/Kemra.Api/Data/Migrations/20261126085452_AddInventory.cs` و`backend/Kemra.Api/Data/Migrations/20261126091354_AddOrders.cs` و`backend/Kemra.Api/Data/Migrations/20261126094417_AddAdminIdentity.cs` و`backend/Kemra.Api/Data/Migrations/20261126100543_AddBanners.cs` و`backend/Kemra.Api/Data/Migrations/20261126103037_AddStoreSettings.cs` و`backend/Kemra.Api/Data/Migrations/20261126105638_AddDiscounts.cs`؛ وجود الملفات لا يثبت تطبيقها على `KemraDev`، والتحقق تم على قاعدة مؤقتة. **التنفيذ الحالي** يتجاوز شرائح المخطط الأصلية: checkout + حجز/تحرير/خصم مخزون + movements + events + idempotency + discounts + Admin + StoreSettings + وسائط + auth + frontend + reports من `Orders`. **لا** notifications أو external payment/shipping/refunds أو customer accounts. Banners منفذة بواجهات Admin/Public على المخطط الموسّع الحالي (انظر «شريحة Banners المنفذة»). StoreSettings يستخدم migration `AddStoreSettings` الموجودة ولا migration جديدة. No real login/provisioning against real DB in this session. واجهات الكتالوج العامة أُضيفت مبكرًا ضمن المرحلة 5 ولا تُحسب إنجازًا للمرحلة 2. بقية الجداول في هذا الملف لم تُنفّذ بعد. خارطة المراحل التنفيذية في [BACKEND_ROADMAP.md](BACKEND_ROADMAP.md)، وخارطة لوحة الأدمن الأمامية في [ADMIN_SHOPIFY_ROADMAP.md](ADMIN_SHOPIFY_ROADMAP.md).

## قرارات معتمدة

- التقنية: C# وASP.NET Core Web API وSQL Server وEntity Framework Core.
- التصنيفات الأساسية: العطور، الكوتشات، والساعات. يمكن إضافة الميكاب والإكسسوارات وتصنيفات أخرى من الأدمن.
- التصنيف يحدد نوع المنتج؛ الكوليكشن مجموعة عرض مستقلة ويمكن أن تحتوي منتجات من تصنيفات متعددة.
- الجمهور خاصية مستقلة: Men, Women, Children, Unisex, NotSpecified.
- EGP هي العملة الافتراضية عند الإطلاق وقابلة للتغيير لاحقًا عبر إعداد المتجر، لكن لا يُحصر المخطط نهائيًا في عملة واحدة ولا يوجد CHECK يحصر العملات. يحفظ الطلب CurrencyCode وقت إنشائه، وتُؤجَّل واجهة اختيار العملة إلى مرحلة ربط الإعدادات بالواجهة.
- المنتج قد يُباع بلا خيارات أو باختيارات فعلية مثل حجم العطر أو مقاس/لون الكوتشي أو درجة الميكاب. لا تُنشأ خيارات وهمية ظاهرة للعميل.
- السلة لا تحجز مخزونًا. يُحجز المخزون عند قبول الطلب. الإلغاء قبل الشحن يحرر الحجز، والشحن يحوله إلى خصم فعلي.
- حساب الأدمن خاص؛ لا يوجد تسجيل عام لحسابات الأدمن. الشراء كضيف هو البداية.
- البانر يدعم صورة أو فيديو، وصورة poster اختيارية للفيديو؛ الملف خارج SQL Server.

## الجداول المقترحة

| الجدول | الغرض والحقول الأساسية |
|---|---|
| Audiences | قائمة الجمهور الثابتة ورموزها وتسمياتها؛ الجمهور مستقل عن التصنيف. |
| Categories | Id, Slug, Name, Description?, IsVisible, IsComingSoon, Position, ParentId?. الوصف الاختياري (حتى 4000 حرف) يظهر في قسم الصفحة الرئيسية وصفحة التصنيف. تُمكّن إضافة أقسام وفئات فرعية من الأدمن. |
| Collections | Id, Slug, Name, NavigationEnabled, HomeEnabled, Position. مجموعات عرض مستقلة عن التصنيف. |
| Products | CategoryId, AudienceId, Title, Description, Brand, الأسعار الحالية، بيانات SEO، tags، حالة النشر، RowVersion، ومصدر اختياري للاستيراد. |
| ProductCollections | علاقة many-to-many بين المنتج والكوليكشن. المفتاح الأساسي (ProductId, CollectionId). |
| ProductOptionGroups | مجموعات خيارات يعرّفها الأدمن على المنتج، مثل اللون أو المقاس أو الحجم. Key فريد داخل المنتج. |
| ProductOptionValues | قيم كل مجموعة: قيمة ثابتة، تسمية عرض، swatch اختياري، وترتيب. القيمة تتبع مجموعة ومنتجًا محددين. |
| Variants | وحدات البيع ذات الخيارات الفعلية: SKU وBarcode اختياريان، السعر والتكلفة والحالة، وOptionsHash فريد لكل منتج. |
| VariantOptionValues | القيم المختارة لكل Variant، مع ProductId, VariantId, GroupId, OptionValueId. |
| ProductImages | ترتيب صور المنتج والنص البديل ومرجع MediaAssets. |
| MediaAssets | بيانات الملف: مزود التخزين ومفتاحه ورابطه ونوعه وحجمه وأبعاده وبصمته. لا تحفظ بايتات الصورة أو الفيديو في SQL. |
| Inventory | سجل مخزون لوحدة البيع: ProductId, VariantId?, OnHand, Reserved, UpdatedAt, RowVersion. المتاح = OnHand - Reserved. |
| InventoryMovements | سجل دائم للتعديل والحجز والتحرير والشحن والإلغاء: المخزون قبل/بعد، السبب، الملاحظة، وBatchId?. أُضيف `OrderId?` و`UserId?` مع FK إلى `Orders` و`AspNetUsers` و`Restrict`، والفهارس `IX_InventoryMovements_OrderId` و`IX_InventoryMovements_UserId`؛ الهدف إبقاء سجل الحركة عند حذف الطلب أو المستخدم. |
| Orders | OrderNumber فريد، CurrencyCode بطول 3، المبالغ الخمسة `decimal(18,2)`، و`DiscountCodeSnapshot?` اختياري `nvarchar(20)` لحفظ الكود المستخدم تاريخيًا بلا FK أو فهرس، و`DiscountId?` اختياري بـFK ‏Restrict إلى `Discounts` وفهرس `IX_Orders_DiscountId` (أُضيف لاحقًا لحد الاستخدام الإجمالي)، الحالات الثلاث المستقلة، IdempotencyKey فريد، RequestHash بطول 64، CreatedAt/UpdatedAt وRowVersion. لا يوجد عمود طريقة دفع بعد. |
| OrderCustomerSnapshots | OrderId PK/FK بلا Identity؛ FullName وPhone وAddressLine1 وCity وCountry مطلوبة؛ Email وAddressLine2 وRegion وPostalCode وNotes اختيارية. |
| OrderItems | OrderId وProductId وVariantId? للمراجع، مع لقطة مستقلة لاسم المنتج والعلامة وSKU والاختيارات والصورة والنص البديل وسعر الوحدة والكمية والخصم وسعر السطر. |
| OrderEvents | OrderId، EventType، PreviousValue?، NewValue?، Reason?، Note? وOccurredAt. الإضافة فقط نية تطبيقية لا يفرضها مخطط EF وحده. |
| Discounts | `Code` مطلوب `nvarchar(20)` فريد وبطول 3–20 بعد التطبيع إلى uppercase في الخدمة، `DiscountType` بـ`percentage` أو `fixed`، `Value` موجب `decimal(18,2)` بسقف 100 للنسبة، `MinimumSubtotal` افتراضه 0 وغير سالب، `StartsAt?`/`EndsAt?` من نوع `date` بيوم نهاية شامل، و`IsActive` افتراضه `true`. ثمانية قيود CHECK (منها قيدا حد الاستخدام الإجمالي) وفهرس فريد `IX_Discounts_Code`؛ بلا FKs من جهة `Discounts` نفسها ولا نطاقات منتج/كوليكشن ولا حدود استخدام لكل عميل ولا seed — حد الاستخدام الإجمالي منفذ (انظر شريحة الخصومات أدناه). |
| Banners | `Id`, `Title?` بطول 256، `Subtitle?` بطول 1000، `Eyebrow?` بطول 60، `CtaLabel?` بطول 64، `CtaLink?` بطول 256 (مسار داخلي آمن تفرضه خدمة الأدمن)، `AltText?` بطول 160، `MediaAssetId` مطلوب، `PosterMediaAssetId?`، `CategoryId?` XOR `CollectionId?` (لا يجتمعان ولا يجتمع أيٌّ منهما مع `CtaLink`)، `Position` غير سالب وغير فريد، و`IsVisible` افتراضه `false`. حقول عرض: `ShowEyebrow/ShowTitle/ShowDescription/ShowButton` افتراضها `true`، `ContentAlignment` ضمن (`left`,`center`,`right`) افتراضه `left`، `OverlayOpacity` بين 0 و100 افتراضه 48، و`StartsAt?`/`EndsAt?` بنافذة سليمة. ستة قيود CHECK، وأربعة FKs بـ`Restrict`، وفهارس تشمل (`IsVisible`,`Position`) و(`IsVisible`,`StartsAt`,`EndsAt`). |
| StoreSettings | صف واحد فقط بـ`Id = 1` ثابت و`ValueGeneratedNever` وCHECK يمنع أي Id آخر؛ `DefaultCurrencyCode` بـ`nchar(3)` وافتراضه `EGP` بلا CHECK يحصر العملات، `LowStockThreshold` بين 1 و999 وافتراضه 4، `SupportEmail` مطلوب بطول 256، `FooterDescription?` بطول 220، وأربعة روابط اختيارية `InstagramUrl` و`FacebookUrl` و`WhatsAppUrl` و`TikTokUrl` بطول 2048 لكل منها. بلا FKs أو فهارس إضافية أو بيانات seed. |
| ASP.NET Core Identity | سبعة جداول لحسابات وأدوار الأدمن: `AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetRoleClaims`, `AspNetUserLogins`, `AspNetUserTokens`. المخطط `Version1` بمفتاح `int` وأسماء `AspNet*`، بلا `AspNetUserPasskeys`؛ لا تسجيل عام ولا بيانات. |

**الحالة التنفيذية للجداول:** من الجدول أعلاه، نُفّذت في الكود/Migration المصدرية فقط: `Audiences`, `Categories`, `Collections`, `Products`, `ProductCollections`, `ProductImages`, `ProductOptionGroups`, `ProductOptionValues`, `Variants`, `VariantOptionValues`, `MediaAssets`, `Inventory`, `InventoryMovements`, `Orders`, `OrderCustomerSnapshots`, `OrderItems`, `OrderEvents`, `AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetRoleClaims`, `AspNetUserLogins`, `AspNetUserTokens`, `Banners`, `StoreSettings`, `Discounts` (27 جدولًا). لم تُنفّذ: لا شيء من جداول المرحلة 2. لا يُعدّ وجود migration دليلًا على تطبيقها على `KemraDev`؛ طُبقت السلسلة الكاملة ورُجعت على قاعدة مؤقتة واحدة ثم حُذفت.

**قرار `Customers`:** لا يُنشأ جدول `Customers`؛ الشراء الحالي كضيف، وتُحفظ بيانات العميل في لقطة `OrderCustomerSnapshots`. Admin **Customers / Analytics / Shipping** مشتقة من أحدث 200 `Orders` + `OrderCustomerSnapshots` snapshots؛ لا حسابات عملاء منفصلة ولا all-time aggregation.

**ASP.NET Identity:** جداول الحسابات والأدوار السبعة جاهزة ضمن تجهيز مخطط المرحلة 2؛ سُجّلت خدمات Identity والبنية الأساسية للمصادقة والسياسة في الخطوة 1b من المرحلة 3، وتسجيل الدخول الفعلي وحماية الـendpoints الإدارية منفّذتان (Owner cookie + CSRF + سياسة `AdminOwnerOnly`).

## شريحة Identity المنفذة

- `KemraDbContext` يرث `IdentityDbContext<ApplicationUser, ApplicationRole, int>` ويستدعي `base.OnModelCreating(modelBuilder)` قبل إعدادات Kemra؛ `ApplicationUser` و`ApplicationRole` فئتان رفيعتان بلا حقول مخصصة.
- المخطط هو `Version1` الافتراضي: سبعة جداول `AspNet*`، ومفاتيح `int Identity`، وفهارس `UserNameIndex` و`EmailIndex` و`RoleNameIndex`، وعلاقات Cascade داخلية بين جداول Identity فقط. لا يوجد `AspNetUserPasskeys` ولا إعداد `Version3`.
- `InventoryMovements.UserId?` يشير إلى `AspNetUsers.Id` بـ`Restrict`، و`InventoryMovements.OrderId?` يشير إلى `Orders.Id` بـ`Restrict`؛ كلاهما بفهرس غير فريد، ولا توجد مستخدمون أو أدوار أو أي بيانات seed.
- سُجّلت في الخطوة 1b من المرحلة 3 خدمات Identity (`AddIdentityCore<ApplicationUser>()`، `AddRoles<ApplicationRole>()`، `AddEntityFrameworkStores<KemraDbContext>()`، `AddSignInManager()`)، ومخططات Cookie/default، وسياسة `AdminOwnerOnly` بدور `Owner` فقط، و`UseAuthentication()`/`UseAuthorization()`.
- أُضيفت endpoints الدخول والخروج والجلسة و`GET .../csrf` في `Endpoints/AuthEndpoints.cs` مع CSRF وسياسة `AdminOwnerOnly`، وأُضيفت endpoints إدارية للتصنيفات والكوليكشنات؛ ولا يوجد تسجيل عام أو bootstrap أو تعيين أدوار تلقائي، ولا صفوف مستخدمين أو أدوار، ولم يُختبر دخول حقيقي بمخزن Identity.

## شريحة Banners المنفذة

- كيان `Banner`، جدول `Banners` و`DbSet<Banner>` في `KemraDbContext`، وmigrationان مصدريتان: `20261126100543_AddBanners.cs` (الجدول والـposter) و`20261209130000_ExpandBannersForHeroContent.cs` (حقول العرض والجدولة وتخفيف قيد الوجهة)؛ وجودهما لا يثبت تطبيقهما على أي قاعدة حقيقية، ولا بيانات seed.
- `Id` مفتاح `int Identity`؛ حقول نصية اختيارية بأطوال: `Title` ‏256، `Subtitle` ‏1000، `Eyebrow` ‏60، `CtaLabel` ‏64، `CtaLink` ‏256، `AltText` ‏160. `MediaAssetId` مطلوب، و`PosterMediaAssetId` و`CategoryId` و`CollectionId` اختيارية في CLR.
- `IsVisible` افتراضه `false` صراحةً؛ هذا قرار مقصود لهذه الشريحة. `Position` غير سالب وغير فريد. حقول العرض: `ShowEyebrow`/`ShowTitle`/`ShowDescription`/`ShowButton` افتراضها `true`، و`ContentAlignment` افتراضه `left`، و`OverlayOpacity` افتراضه 48. `StartsAt?`/`EndsAt?` من نوع `datetimeoffset`، و`RowVersion` و`CreatedAt`/`UpdatedAt` بطوابع خادمية.
- أربعة FKs فقط، كلها بـ`DeleteBehavior.Restrict`: اثنان إلى `MediaAssets` للوسيط الأساسي والـposter، وواحد إلى `Categories`، وواحد إلى `Collections`. لا توجد navigation عكسية تُضاف إلى الكيانات الثلاثة القائمة.
- فهارس غير فريدة: `IX_Banners_MediaAssetId` و`IX_Banners_PosterMediaAssetId` و`IX_Banners_CategoryId` و`IX_Banners_CollectionId` و`IX_Banners_IsVisible_Position` و`IX_Banners_Visibility_Window` ‏(`IsVisible`,`StartsAt`,`EndsAt`)، إلى جانب `PK_Banners`.
- ستة قيود CHECK: `CK_Banners_Position`؛ `CK_Banners_Destination_NotBoth` (لا يجتمع Category وCollection؛ غياب الوجهة المهيكلة مسموح لبنرات `CtaLink` الخالصة)؛ `CK_Banners_Poster_NotPrimary`؛ `CK_Banners_ContentAlignment` ضمن (`left`,`center`,`right`)؛ `CK_Banners_OverlayOpacity` بين 0 و100؛ `CK_Banners_Schedule_Window` يفرض ‎`EndsAt ≥ StartsAt`‎ عند وجودهما.
- تُفرض قواعد إضافية في خدمة الأدمن (`BannerEndpoints`) لأن CHECK عادي داخل `Banners` لا يقرأ `MediaAssets.Kind`: الأساسي موجود وصالح (Image/Video)، والـposter موجود من نوع Image ومختلف عن الأساسي ومسموح فقط مع أساسي فيديو، والوجهة المهيكلة موجودة، ولا يجتمع `CtaLink` مع وجهة مهيكلة، و`CtaLink` مسار داخلي آمن. لا تُخزَّن نسخة من `Kind` في البانر.
- واجهات برمجة البنرات منفذة: إدارة محمية بـOwner+CSRF في `Endpoints/BannerEndpoints.cs` (`/api/v1/admin/banners` CRUD كامل مع ETag من RowVersion دون فرض `If-Match` في v1)، وقراءة عامة `GET /api/v1/catalog/banners` تعرض المرئي داخل نافذة الجدولة (النهاية شاملة، UTC) مرتبة بـ`Position` ثم `Id` وبـDTO آمن منفصل. الواجهة الأمامية مربوطة بهما، مع بقاء البنرات المحلية القديمة في المتصفح كـfallback احتياطي عند فشل الطلب فقط (نجاح فارغ من الـAPI يعني عدم إظهار أي Hero).

## شريحة StoreSettings المنفذة

- كيان `StoreSettings`، جدول `StoreSettings` و`DbSet<StoreSettings>` في `KemraDbContext`، ومigration مصدرية `backend/Kemra.Api/Data/Migrations/20261126103037_AddStoreSettings.cs`؛ لا إعداد اتصال دائم بها، والتحقق تم على قاعدة مؤقتة فقط، ولا بيانات seed.
- متجر Kemra واحد: `Id` ثابت قيمته `1` مع `ValueGeneratedNever()` و`CK_StoreSettings_Singleton` بشرط `[Id] = 1`؛ لا توجد أعمدة متاجر أو مستأجرين ولا صفوف أخرى مقبولة.
- `DefaultCurrencyCode` مطلوب `nchar(3)`، وقيمته الافتراضية `EGP` في CLR وDB، بلا CHECK ولا قيد يمنع عملات أخرى مستقبلًا. واجهة اختيار العملة مؤجلة إلى مرحلة ربط الإعدادات بالواجهة.
- `LowStockThreshold` عدد صحيح مطلوب افتراضه `4`، مع `CK_StoreSettings_LowStockThreshold` بشرط `[LowStockThreshold] BETWEEN 1 AND 999`. هو إعداد عام يُقارَن لاحقًا بـ`OnHand - Reserved`، ولا يُخزَّن في صفوف `Inventory` ولا يوجد عمود `Available` فيها.
- `SupportEmail` مطلوب `nvarchar(256)`. `FooterDescription?` اختياري `nvarchar(220)`؛ القيمة الفارغة تعني إخفاء الوصف. روابط `InstagramUrl` و`FacebookUrl` و`WhatsAppUrl` و`TikTokUrl` اختيارية `nvarchar(2048)`؛ التحقق المستقبلي يقبل روابط مطلقة `http` أو `https` فقط، ويحوّل الفراغ إلى `NULL` لإخفاء القناة.
- القيم الافتراضية الحالية للواجهة موثّقة هنا فقط، **وليست مزروعة في قاعدة البيانات**: البريد `support@kemra.com`، حد المخزون `4`، وصف الفوتر `Perfume, sneakers, and watches with an ancient soul and a modern spirit.`، وروابط `https://www.instagram.com/kemra_perfumes/` و`https://www.facebook.com/share/18zhs9SmXH/` و`https://wa.me/201141613775` و`https://www.tiktok.com/@kemra.perfumes`. عند غياب الصف ترجعها الخدمة مستقبلًا دون كتابة، وأول حفظ من الأدمن ينشئ الصف.
- لا FKs ولا علاقات ولا فهارس عدا `PK_StoreSettings`، ولا حقول دفع أو أسرار أو تعدد متاجر أو `RowVersion`. **منفذة:** `StoreSettingsEndpoints` `GET /api/v1/store-settings`, `GET/PUT /api/v1/admin/store-settings`; Admin Store Settings + Contact + Footer؛ `SupportEmail`, `FooterDescription`, socials, `LowStockThreshold`, `DefaultCurrencyCode` محفوظة. تعديلات الآن تُحفظ على `StoreSettings` الموجود إذا كانت migration `AddStoreSettings` مطبقة؛ لا migration جديدة. last-save-wins ولا ETag. عند غياب الصف تُعاد قيم فارغة دون كتابة، وأول `PUT` ينشئ `Id=1`، وهو استبدال كامل: تفريغ الوصف أو روابط التواصل يمسح قيمها المخزنة، بينما البريد والحد مطلوبان دائمًا ولا يمكن مسحهما.

## شريحة Discounts المنفذة

- كيان `Discount` و`DbSet<Discount>` وجدول `Discounts` في `KemraDbContext`، مع migration مصدرية `backend/Kemra.Api/Data/Migrations/20261126105638_AddDiscounts.cs`؛ لم تُطبَّق على `KemraDev`، والتحقق تم على قاعدة مؤقتة فقط، ولا بيانات seed، ولم تعدَّل migrations سابقة.
- الخصم في الإصدار الأول كود يُطبَّق **مرة واحدة على إجمالي الطلب**، على `Subtotal` قبل الشحن والضرائب. `Orders.DiscountAmount` هو مبلغ الخصم المطبَّق؛ و`OrderItems.DiscountAmountSnapshot` يظل مخصصًا لخصومات البنود المؤجلة **بلا تغيير في معناه أو نوعه أو قيده**. بهذا حُسم التعارض السابق: الأول كوبون على مستوى الطلب منفصل عن خصوم الأبند، وليس مجموعها.
- أُضيف `Orders.DiscountCodeSnapshot?` بطول 20 (`nvarchar(20)`) لحفظ الكود المستخدم تاريخيًا؛ `RequestHash` يتضمن الكود الموحَّد لكنه هاش غير قابل للاسترداد. العمود لقطة فقط: بلا FK إلى `Discounts` وبلا فهرس، وقيمته `NULL` عندما لا يُستخدم كود. تعديل الكود أو حذفه لاحقًا لا يعيد كتابة الطلب.
- `Code` مطلوب `nvarchar(20)` مع فهرس فريد `IX_Discounts_Code`؛ التطبيع إلى uppercase وتحقق الصيغة `^[A-Z0-9][A-Z0-9_-]{2,19}$` مسؤولية الخدمة المستقبلية، وقيد DB يضمن الطول فقط.
- `DiscountType` مطلوب بقيم `percentage` أو `fixed`؛ `Value` مطلوب `decimal(18,2)` أكبر من صفر، والخصم الثابت لا يتجاوز `Subtotal`. `MinimumSubtotal` مطلوب `decimal(18,2)` بافتراض `0` وغير سالب، حتى لا يظهر `NULL` في المقارنات أو الحساب.
- `StartsAt?` و`EndsAt?` من نوع SQL `date` (لا وقت ولا منطقة زمنية)؛ **يوم النهاية شامل** وفقًا لتاريخ المتجر في مصر. الخدمة المستقبلية تحوّل نصوص الواجهة `YYYY-MM-DD` إلى `DateOnly`، وتتحقق من الترتيب، وتقارن `EndsAt` بيوم المتجر بدل تحويله إلى وقت نهاية اليوم.
- `IsActive` مطلوب وافتراضه `true` لمطابقة نموذج الأدمن الحالي. القيم النقدية والحد الأدنى بعملة المتجر الحالية، بلا تحويل أو تعدد عملات؛ عند تغيير `StoreSettings.DefaultCurrencyCode` مستقبلًا يلزم مراجعة أو إيقاف الأكواد النشطة.
- القيود الثمانية: `CK_Discounts_Code_Length` (`LEN([Code]) BETWEEN 3 AND 20`)، `CK_Discounts_Type` (`[DiscountType] IN ('percentage', 'fixed')`)، `CK_Discounts_Value_Positive` (`[Value] > 0`)، `CK_Discounts_Percentage_Max` (`[DiscountType] <> 'percentage' OR [Value] <= 100`)، `CK_Discounts_MinimumSubtotal_NonNegative` (`[MinimumSubtotal] >= 0`)، و`CK_Discounts_Date_Order` (`[EndsAt] IS NULL OR [StartsAt] IS NULL OR [EndsAt] >= [StartsAt]`)، و`CK_Discounts_UsageCount_NonNegative` (`[UsageCount] >= 0`)، و`CK_Discounts_MaxUsageCount_Positive` (`[MaxUsageCount] IS NULL OR [MaxUsageCount] >= 1`). لا FKs من `Discounts` نفسها ولا فهارس أخرى عدا الـPK وفهرس الكود الفريد وفهرس `IX_Orders_DiscountId` على الطلبات.
- الحساب والتقريب النهائيان على الخادم عند إنشاء الطلب: مرة واحدة على إجمالي الطلب إلى منزلتين عشريتين بـ`MidpointRounding.AwayFromZero` للمبالغ الموجبة، بما يطابق تقريب JavaScript الحالي.
- الحد الإجمالي للاستخدام منفذ في الخلفية (`UsageCount`/`MaxUsageCount` على الخصومات و`DiscountId` على الطلبات؛ طُبّق الترحيل على قاعدة الاختبار `KemraMigrationCheck_20261126` فقط ولم يُطبق على الإنتاج، ونجحت مجموعات SQL الثلاث A/B/C بما فيها سيناريوا التراجع، وفحوص الوحدة والواجهة ناجحة)؛ ولا نطاقات منتجات/كوليكشن، ولا أنواع متقدمة (شحن مجاني أو اشترِ X واحصل على Y أو خصم تلقائي)، ولا حدود لكل عميل.

## العلاقات والقيود المهمة

- كل منتج له تصنيف أساسي واحد، ويمكنه الانضمام لأكثر من كوليكشن.
- ProductOptionValues يجب أن تنتمي إلى ProductOptionGroups التابعة للمنتج نفسه.
- VariantOptionValues تربط Variant بمجموعة وقيمة من المنتج نفسه عبر مفاتيح أجنبية مركبة.
- منع اختيار أكثر من قيمة من المجموعة نفسها في Variant واحد: نُفّذ في شريحة الكتالوج كمفتاح أساسي مركّب `(VariantId, GroupId)` في `KemraDbContext.cs`، وهو أقوى من فهرس فريد منفصل.
- الخادم يتحقق أن كل مجموعة إلزامية لها اختيار، وأن تركيبة الـVariant كاملة وصالحة.
- OptionsHash يُحسب من معرّفات مجموعات وقيم ثابتة مرتبة، لا من labels أو أسماء الألوان القابلة للتغيير. فهرس فريد (ProductId, OptionsHash) يمنع تكرار التركيبة.
- SKU وBarcode فريدان عند وجودهما، باستخدام فهارس فريدة مفلترة للسماح بالقيمة الفارغة.
- المخزون لوحدة منتج بلا خيارات يكون على مستوى المنتج؛ ومع وجود خيارات يكون لكل Variant سجل مخزون. لا تُخلط الطريقتان للمنتج نفسه. نُفّذت شريحة الجدول: فهرس فريد مفلتر على `ProductId` عند `VariantId IS NULL` يمنع تكرار سجل المنتج، وفهرس فريد مفلتر على `(ProductId, VariantId)` عند `VariantId IS NOT NULL` يمنع تكرار سجل الـVariant، والـFK المركّب `(ProductId, VariantId) → Variants(ProductId, Id)` يمنع ربط Variant بمنتج آخر. أما منع خلط الطريقتين للمنتج نفسه فيُفرض في خدمة المخزون لاحقًا؛ المخطط وحده لا يدّعي فرضه.
- لا يُستخدم Trigger لمنع خلط مخزون المنتج والـVariants في البداية. كل عمليات الإنشاء والتحويل تمر عبر خدمة واحدة في الـAPI ومعاملة تقفل سجل المنتج قبل تعديل طريقة تتبع المخزون. إذا أضيف كاتب مباشر لقاعدة البيانات لاحقًا، يُراجع خيار Trigger set-based ويُختبر على التعديلات متعددة الصفوف.
- قيود مباشرة في قاعدة البيانات: الكميات غير سالبة، Reserved <= OnHand، الكمية المطلوبة موجبة، SKU/Barcode/Slug/OrderNumber فريدة، وFKs تمنع ربط السجلات بمنتج أو خيار خاطئ. نُفّذت قيود `Inventory` باسم `CK_Inventory_OnHand_NonNegative` و`CK_Inventory_Reserved_NonNegative` و`CK_Inventory_Reserved_NotExceedOnHand`. نُفّذت أيضًا قيود `CK_Orders_*_NonNegative` الخمسة، وقيود الحالات الثلاث، و`CK_OrderItems_Quantity_Positive` وقيود المبالغ غير السالبة في `OrderItems`، والفهارس الفريدة `IX_Orders_OrderNumber` و`IX_Orders_IdempotencyKey`.
- Available قيمة محسوبة من `OnHand - Reserved` ولا تُخزن كحقيقة مستقلة؛ لا يوجد عمود `Available` في كيان `Inventory`.
- فهرس حركات الدفعات فريد على `(BatchId, InventoryId)` فقط عندما `BatchId IS NOT NULL`؛ الحركات العادية بلا `BatchId` لا تمنع حركات لاحقة للمخزون نفسه. نُفّذ باسم `IX_InventoryMovements_BatchId_InventoryId`.
- العملة الافتراضية EGP عند الإطلاق وقابلة للتغيير لاحقًا عبر `StoreSettings.DefaultCurrencyCode`، لكن `Orders.CurrencyCode` يحفظ عملة الطلب ولا يوجد قيد يحصر قاعدة البيانات في EGP إلى الأبد.
- حد المخزون المنخفض إعداد عام واحد في `StoreSettings`، يُستخدم مستقبلًا مع `Available = OnHand - Reserved`، ولا يُخزَّن في صفوف `Inventory`.

## المخزون والتزامن

**نطاق المخزون المنفذ:** `Inventory`, `InventoryMovements`, checkout reservations, cancellation release, shipped conversion, order-aware + `OrderId`, manual/bulk adjustments, per-variant inventory + ETag + conditional updates. كل تغيير فعلي في `OnHand` (تعديل مفرد أو جماعي أو محرر المنتج/الخيار أو مخزون افتتاحي `InitialStock`) يسجل حركة بقيم قبل/بعد؛ لا حركة عند عدم التغيير؛ التعديلات الإدارية لا تغيّر `Reserved`؛ ويُطبَّق تحقق صريح `OnHand >= Reserved` للمنتج البسيط وللـVariants في كل الحالات (draft/archived/published) ويعيد 409. تعديلات المخزون الجماعية تتحقق من الدفعة كاملة قبل التطبيق ثم تحفظ دفعة واحدة داخل معاملة واحدة مع rollback صريح؛ التعارض التزامني في المخزون 409 وفي تعديل المنتج 412؛ يُصنَّف تعارض القيد الفريد المحدد بالفهرس (SEO/‏Variant/‏Inventory) فقط عند تحديد الفهرس من خطأ المزود مع التقاط التزامن قبله دائمًا، وتسقط انتهاكات 2601/2627 الأخرى إلى تعارض فريد محايد، وأي فشل قاعدة بيانات آخر 503. لا locations أو incoming stock أو oversell protection beyond current transaction/`RowVersion`. `UserId` للحركات موجود schema-side لكن callers الحالية لا تُسجلها دائمًا. **Conditional reservation proof on real SQL:** verified only for C-02 single-line concurrent checkout; أُضيفت سيناريوهات SQL لسباق آخر قطعة (بسيط وVariant) والحجز الشرطي الأوسع في `checkout-reservation-sql` شُغّلت في 9 ديسمبر 2026 على قاعدة الاختبار ونجحت **4/4** (تشمل فحص عودة العدادات للأساس). حالة تحقق H-01: السيناريوهات الثمانية الأصلية في `h01-inventory-sql` نجحت في تشغيل سابق مصرح به على قاعدة الاختبار المؤقتة (افتتاحية منتج بسيط، وتغيير/no-op عبر الدفعة، وحفظ Reserved ورفض ما دونه، وETag مفقود/قديم، وتزامن RowVersion بين DbContextين، وذرية الدفعة عند فشل التحقق، وعودة العدادات إلى الأساس)؛ وشُغّلت الستة الإضافية (افتتاحية Variant، ومحرر المنتج، وPUT variants) في 9 ديسمبر 2026 ضمن `h01-inventory-sql` بنجاح 14/14، فصارت افتتاحية Variant مثبتة بـSQL ضمن ذلك النطاق. والـrollback عند فشل قاعدة البيانات أثناء الحفظ **غير مثبت حتميًا** لغياب خطاف حقن آمن، مع بقاء توصيلاته مغطاة بفحوص الوحدة no-SQL. ولا تثبت هذه الفحوص جاهزية إنتاجية. النقاط التالية تعكس contracts وبعضها verified no-SQL وبعضها SQL pending:

1. إضافة المنتج للسلة لا تحجز الكمية.
2. عند قبول الطلب، ينفذ الخادم تحديثًا ذريًا مشروطًا داخل معاملة: يحجز الكمية فقط إذا كان OnHand - Reserved >= requested quantity.
3. يتحقق الخادم من عدد الصفوف المتأثرة؛ إذا لم يُحدّث سجل المخزون، تُلغى المعاملة ويُعاد تعارض مخزون واضح.
4. إذا وصل طلبان على آخر قطعة، ينجح حجز واحد فقط. لا نعتمد على قراءة مخزون قديمة من الواجهة أو توقيت ضغط الأزرار.
5. إلغاء الطلب قبل الشحن يخفض Reserved ويضيف حركة تحرير. الشحن يخفض OnHand وReserved معًا ويسجل حركة الشحن.
6. كل الحركات تُسجل مع قيم قبل/بعد والسبب والطلب والفاعل عند توفره. تستخدم تعديلات الإدارة السبب `AdminAdjustment`، ويستخدم المخزون الافتتاحي عند إنشاء المنتج/الخيار السبب `InitialStock`.
7. لا تُحرر حجوزات COD تلقائيًا بمهلة قبل اعتماد سياسة تشغيل واضحة.
8. RowVersion يساعد على اكتشاف التعديلات الإدارية المتزامنة، لكنه لا يستبدل تحديث الحجز الشرطي الذري.

## الطلبات والحالات

الحالات مستقلة:

- OrderStatus: New ثم Confirmed أو Cancelled. الإلغاء نهائي، والطلب المؤكد لا يلغى بعد الشحن ضمن النطاق الأولي.
- PaymentStatus: Pending أو Paid عند الإطلاق. Failed وRefunded يؤجلان حتى إضافة الدفع الإلكتروني والاسترداد. إنشاء طلب COD لا يجعله مدفوعًا.
- FulfillmentStatus: Unfulfilled ثم Preparing ثم Shipped ثم Delivered. لا توجد Cancelled هنا؛ الإلغاء ضمن OrderStatus.

تُسجل `OrderCreated` + كل نقلة حالة في `OrderEvents` داخل نفس معاملة التغيير. العميل لا يستطيع إرسال أو تعديل إجمالي الطلب أو حالة الدفع. append-only على مستوى DB غير مفروض في schema الحالية.

## شريحة مخطط الطلبات المنفذة

- **شريحة المخطط الأصلية:** الجداول الأربعة + relations + constraints + indexes عبر `backend/Kemra.Api/Data/Migrations/20261126091354_AddOrders.cs`. **التنفيذ الحالي** يضيف checkout + services + inventory reservation + discounts + frontend + event history + idempotency. لا notifications أو external payment/shipping. SQL verification على real SQL Server not run in this session.
- `Orders.Id` و`OrderItems.Id` و`OrderEvents.Id` من نوع `int Identity`؛ `OrderCustomerSnapshots.OrderId` هو PK/FK بلا توليد قيمة. المبالغ `decimal(18,2)` والكميات `int`.
- `OrderNumber` مطلوب بحد 32 وفريد؛ `IdempotencyKey` مطلوب بحد 128 وفريد عالميًا؛ `RequestHash` مطلوب بطول 64 لـSHA-256 unkeyed بصيغة uppercase hex، مولد على الخادم من canonical request. keyed HMAC قرار منفصل ولا key material.
- `CurrencyCode` مطلوب بطول 3 (`nchar(3)`)؛ القيمة الافتراضية `EGP` يحددها التطبيق، بلا قيد DB يحصر العملات. لا يوجد عمود طريقة دفع في هذه الشريحة.
- `DiscountAmount` هو مبلغ كود الخصم المطبَّق على `Subtotal` قبل الشحن والضرائب، مع `DiscountCodeSnapshot?` اختياري `nvarchar(20)` بلا FK أو فهرس؛ أما `OrderItems.DiscountAmountSnapshot` فهو لخصم البنود المؤجل ولا يُغيَّر. المبالغ موثّقة في شريحة `Discounts` أعلاه، ولا قيد DB يفرض صيغة `Subtotal - DiscountAmount` قبل الخدمة.
- قيم البداية الموثقة هي `OrderStatus = New` و`PaymentStatus = Pending` و`FulfillmentStatus = Unfulfilled`، مع قيود CHECK تسمح بقيم المراحل الموثقة؛ قواعد الانتقال تُطبّق في التطبيق لاحقًا وليست جزءًا من المخطط.
- حقول لقطة `OrderItems` مستقلة تمامًا عن الكتالوج؛ FK المركّب `(ProductId, VariantId) → Variants(ProductId, Id)` يمنع ربط Variant بمنتج آخر، وكل الـFKs بـ`Restrict`.
- الأطوال غير المذكورة صراحةً تتبع اصطلاح الكود: أسماء/عناوين 256، هاتف 64، PostalCode 32، حالات 32، EventType 64، Reason 128، Note 2000، لقطة الصورة 2048، لقطة الخيارات 1024.
- `OrderEvents` معدّة للإضافة من التطبيق فقط؛ مخطط EF لا يضمن append-only، ولا يوجد سلوك تسجيل أحداث بعد.

## إنشاء الطلب ومنع التكرار

يرسل العميل معرفات المنتجات والـVariants والكميات، رمز خصم، بيانات العميل، طريقة الدفع ومفتاح idempotency. لا يرسل أسعارًا أو إجماليات موثوقة.

- قبل إنشاء الهاش والحجز، تُوحّد عناصر الطلب: السطور المتكررة لنفس (ProductId, VariantId) تُجمع في كمية واحدة أو تُرفض بوضوح.
- RequestHash يُحسب على خادم التطبيق من التمثيل المعياري للبيانات المسموح بها، مع ترتيب ثابت للعناصر، وتوحيد رمز الخصم، ويتضمن بيانات الطلب التي تغيّر نتيجته.
- **Decision Required:** لأن الهاش يتضمن بيانات ضيف قد تكون قابلة للتخمين، يمكن تفضيل HMAC-SHA-256 بمفتاح سري محفوظ على الخادم بدل SHA-256 unkeyed لبيانات شخصية، مع provisioning + rotation + backward compatibility + التحقق من RequestHash القديمة. التنفيذ الحالي SHA-256 ولا سر مضاف.
- مفتاح idempotency فريد: المفتاح نفسه مع نفس الهاش يعيد الطلب السابق بلا حجز جديد؛ المفتاح نفسه مع هاش مختلف يُرفض بتعارض 409.
- **سباق الطلبات المتزامنة:** التحقق الأولي بالهاش وحده لا يكفي. عند `DbUpdateConcurrencyException` أو `DbUpdateException` unique `2601` / `2627` بعد فشل `SaveChanges`، ينفذ `ReplayCheckoutAfterRaceAsync`: `RollbackAsync(CancellationToken.None)`, `ChangeTracker.Clear`, re-query `IdempotencyKey`, verify `RequestHash` ordinal. matching `RequestHash` → return original `CheckoutOrderReceiptDto` `200`, differing `RequestHash` → `409`, no matching `IdempotencyKey` → caller conflict / stock conflict without duplicate. Both `DbUpdateConcurrencyException` + `DbUpdateException` unique call same helper. No `Order` + `Inventory` + `InventoryMovement` + `OrderEvent` duplicate + no schema.
- **Unit-tested no SQL Server:** Scenario A same key + same request replays original; Scenario B same key + different request `409`; Scenario C no raced order + normal checkout source; shared exception wiring; normal order + inventory `OrderReserved` + `OrderCreated` + one `SaveChanges` per phase + commit source checks. Simulated concurrency only at this test layer; verified SQL Server scope + remaining checks are recorded in **C-02** in [BACKEND_ROADMAP.md](BACKEND_ROADMAP.md).
- **C-01 `ETag`.** `AdminOrderDto.ETag`, SQL Server `Order.RowVersion`, `FormatProductTag`, `SetProductTag`, `CheckIfMatch`, `If-Match`, `IfMatchResult`. JSON output property `eTag`, exact quoted strong base64 value; frontend `adminOrders.toUiOrder`, `order.eTag`, `etag`, `If-Match`, `updateAdminOrder`, `AdminOrdersPage`, `AdminShippingPage`. Preserve `428`, `400`, `412`; `DbUpdateConcurrencyException`, `ETag`, no concurrency weakening. No-SQL + serialization/frontend checks passed. SQL Server `Order.RowVersion`: current ETag accepted; stale `If-Match` rejected **412**, not `409`; actual `DbUpdateConcurrencyException` verified with two `DbContext`s. **BLOCKED:** full Owner-authenticated HTTP `PATCH`; no existing Owner credentials/session; Owner provisioning prohibited. `Inventory.RowVersion` / `Inventory` checks are outside verified C-01 scope; no production-readiness claim.
- الخادم يعيد حساب السعر والخصم والشحن والضريبة من البيانات المعتمدة لديه، ثم يحجز المخزون وينشئ Order وOrderItems ولقطة العميل والحركات والأحداث داخل معاملة واحدة.
- عند فشل أي خطوة، تتراجع المعاملة كاملة، فلا يبقى حجز بلا طلب أو طلب بلا حجز.

## الصور والفيديو والبنرات

- MediaAssets يحتفظ ببيانات الملف ومكانه؛ الملفات نفسها في خدمة تخزين خارج SQL Server.
- Banners.MediaAssetId يشير إلى الصورة أو الفيديو؛ PosterMediaAssetId اختياري لصورة بديلة للفيديو، مع قيد يمنع تطابقه مع الوسيط الأساسي.
- خدمة الأدمن تتحقق عند إضافتها أن poster صورة وأن الوسيط الأساسي صورة أو فيديو صالح؛ لا يمكن فرض هذين الشرطين بقيد CHECK عادي بين جدولين، ولا تُخزَّن نسخة من `MediaAssets.Kind` في `Banners`.
- وجهة زر البانر مرجع إلى تصنيف أو كوليكشن موجود، وليس رابطًا داخليًا حرًا؛ يفرض CHECK وجود وجهة واحدة بالضبط. إضافة تصنيف لا تنشئ بانرًا تلقائيًا.
- قرار مزود التخزين، حد الحجم، وطريقة الرفع يظل مفتوحًا إلى مرحلة اختيار الخدمة.

## ما هو مؤجل وما يحتاج قرارًا

- الاستضافة والمنطقة والدومين، تخزين الصور/CDN، الشحن والضرائب، قناة الإشعارات ومزودها.
- سياسة تأكيد وإلغاء طلبات COD ومتى يحرر الحجز.
- بوابة الدفع الإلكتروني والاسترداد وwebhooks.
- حسابات العملاء وسجل `Customers` منفصل مؤجّلان بقرار مؤكد؛ الشراء الحالي كضيف، وتُحفظ بيانات العميل ضمن لقطة الطلب `OrderCustomerSnapshots`. سياسة الاحتفاظ ببيانات الضيوف ما زالت تحتاج قرارًا.
- حُسم معنى `Order.DiscountAmount` مقابل `OrderItem.DiscountAmountSnapshot`: الأول كوبون مطبَّق مرة واحدة على إجمالي الطلب، والثاني مخصص لخصومات البنود المؤجلة؛ لا يُغيَّر أي منهما الآن.
- خدمة الخصم/checkout والتقريب النهائي مؤجلة: التقريب مرة واحدة إلى منزلتين بـ`MidpointRounding.AwayFromZero`، والخصم الثابت مقيّد بعدم تجاوز `Subtotal`.
- قيمة الخصم والحد الأدنى بعملة المتجر الحالية؛ عند تغيير `StoreSettings.DefaultCurrencyCode` يلزم مراجعة أو إيقاف الأكواد النشطة، ولا يوجد تحويل عملات. حدود الاستخدام ونطاقات المنتجات/الكوليكشن وأنواع الخصم المتقدمة مؤجلة أيضًا.
- نقل تعديلات localStorage وIndexedDB التجريبية، أو استبدالها ببذرة نظيفة.
- خدمة إعدادات المتجر وربطها بواجهة الأدمن، بما فيها واجهة اختيار العملة والتحقق من روابط `http`/`https`. عند غياب صف `StoreSettings` تُعاد القيم الافتراضية الموثقة أعلاه دون كتابة، وأول حفظ أدمن ينشئ الصف بـ`Id = 1`.
- مواقع مخزون متعددة، المخزون الوارد، نطاقات الخصم المتقدمة، المفضلة والتقييمات على مستوى المستخدم.
- هدف اختبار الضغط: عدد زوار متزامنين، معدل طلبات، وزمن استجابة مقبول بعد اختيار الاستضافة.

**حالة التنفيذ:** شرائح الكتالوج والمخزون ومخطط الطلبات وIdentity وBanners وStoreSettings وDiscounts (27 جدولًا) موجودة كنماذج EF Core و13 migration مصدرية؛ لا جدول متبقٍّ من المرحلة 2. تاريخياً أكد فحص سجل SQL في 4 ديسمبر 2026 وجود الـ10 migrations السابقة على `KemraDev`؛ وتحديث لاحق بفحص قراءة فقط أكد تطبيق الـ13 كلها على `KemraDev` (بما فيها `20261209130000_ExpandBannersForHeroContent`) دون أي كتابة. لا تنشئ جداول أو migrations إضافية قبل مراجعة نماذج EF Core والقيود والاختبارات المقترحة.
