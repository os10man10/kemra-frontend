# Kemra.Api

ASP.NET Core 10 Web API (`net10.0`). يشمل المرحلة 1 وشرائح الكتالوج والمخزون ومخطط الطلبات وIdentity والبنرات وإعدادات المتجر والخصومات من المرحلة 2: إعداد EF Core لمزوّد SQL Server، و27 جدولًا في النموذج، مع 13 migration مصدرية في `Data/Migrations/`. تحقق من السلسلة الكاملة على قاعدة مؤقتة ثم حُذفت، بينما لا يوجد إعداد اتصال دائم ولا تطبيق على `KemraDev`. سُجّلت البنية الأساسية للمصادقة والسياسة في الخطوة 1b، وأُضيفت شريحة دخول/خروج الأدمن بـCookie مع CSRF وقفل Identity وتحديد معدل محاولات الدخول؛ لم يُختبر تسجيل دخول حقيقي على قاعدة منفصلة، وتوجد الآن واجهات إدارة للمنتجات البسيطة والتصنيفات والكوليكشنات ورفع/استعراض الوسائط؛ إدارة Variants وخدمات الطلبات والمخزون والخصومات ما زالت غير مكتملة.

## Endpoints

### `GET /api/v1/health`

فحص بسيط لعملية الـAPI (liveness). لا يتصل بأي قاعدة بيانات أو خدمة خارجية.

```json
{
  "status": "ok",
  "service": "kemra-api",
  "checkedAt": "2026-11-25T12:00:00Z"
}
```

مثال:

```sh
curl http://localhost:5080/api/v1/health
```

### دخول الأدمن

- `GET /api/v1/admin/auth/csrf`: يصدر request token في الحقل `token` ويخزّن كوكي `.Kemra.Antiforgery` HttpOnly؛ الرد `no-store`. في `Development` تكون السياسة `SameAsRequest` لأن الخادم المحلي على `http://localhost:5080`، وفي غيرها `Always` لأن الإنتاج يجب أن يكون خلف HTTPS. لا يقرأ العميل الكوكي بل يرسل القيمة في الترويسة `X-CSRF-TOKEN`.
- `POST /api/v1/admin/auth/login`: جسم `{ "email": "...", "password": "..." }`؛ يتطلب CSRF صالحًا. يستخدم `SignInManager.CheckPasswordSignInAsync` مع `lockoutOnFailure: true` ثم يتحقق من دور `Owner`، ولا يصدر كوكي الجلسة إلا بعد نجاح الاثنين. أي فشل (بريد غير معروف، كلمة خطأ، قفل، أو دور غير Owner) يعطي `401` عامًا؛ أخطاء المخزن تعطي `503` عامًا. عند إيميل غير معروف تُشغَّل تجزئة وهمية عبر `PasswordHasher` لإقارب زمن الرد من كلمة مرور خاطئة، دون تغيير الرسالة أو الكشف عن وجود الحساب. مسار الدخول محدد بـ5 محاولات/دقيقة لكل IP ويرد `429` بعدها.
- `GET /api/v1/admin/auth/session`: محمي بـ`AdminOwnerOnly`؛ يرد `{ "authenticated": true }` فقط، بلا بريد أو دور أو معرّف. المجهول يحصل على `401` وغير Owner على `403`.
- ما من ردّ دخول أو خروج يعيد CSRF؛ بعد أي تغيير جلسة يجب طلب `GET /api/v1/admin/auth/csrf` من جديد، وهو يصدر رمزًا مناسبًا للهوية الحالية.
- `POST /api/v1/admin/auth/logout`: محمي بسياسة `AdminOwnerOnly` وCSRF.
- كوكي الجلسة `HttpOnly` و`SameSite=Lax` مع مدة 8 ساعات وتمديد منزلق عند النشاط. سياسة `Secure` هي `SameAsRequest` في `Development` لأن الخادم المحلي يعمل على `http://localhost:5080`، و`Always` في غير `Development` لأن الإنتاج يجب أن يكون خلف HTTPS؛ لذلك لا يرفض `GET .../csrf` على http محليًا. فحوص smoke الأساسية تعمل على `https://127.0.0.1` بشهادة تطوير محلية ورد تحقق شهادة خاص بالاختبار فقط، مع فحص منفصل على http في Development. تنبيه CodeQL على سطر Development مقصود ويمكن إغلاقه بـ`Dismiss` بالسبب `used in tests/dev only`.
- CORS يسمح بالـcredentials فقط مع `Cors:AllowedOrigins` (أربعة origins في `Development`)، بلا wildcard. لا توجد مسارات تسجيل أو استعادة كلمة مرور أو 2FA أو إدارة حسابات عبر HTTP.
- **مؤجل:** إثبات تسجيل دخول ناجح بكلمة مرور حقيقية مقابل مخزن Identity على قاعدة منفصلة؛ فحوص المشروع الحالية تختبر البنية وCSRF وCORS والـrate limit وسياسة الخروج دون قاعدة بيانات.

## توثيق API

قالب ASP.NET Core 10 يوفّر مستند OpenAPI بصيغة JSON على:

```text
GET /openapi/v1.json
```

المستند مُفعّل في بيئة `Development` فقط، ويحتوي جميع المسارات المسجلة حاليًا (الصحة والكتالوج العام والإداري والطلبات والخصومات والإعدادات والوسائط والمصادقة؛ 46 مسارًا، منها 40 مسماة). لا واجهة Scalar/UI محليًا في هذه المرحلة.

## نموذج الكتالوج

- `Data/KemraDbContext.cs` يعرّف العلاقات والقيود والفهارس بـFluent API.
- `Models/` يحتوي الكيانات: `Audience`, `Category`, `Collection`, `Product`, `ProductCollection`, `ProductOptionGroup`, `ProductOptionValue`, `Variant`, `VariantOptionValue`, `MediaAsset`, `ProductImage`, `Banner`.
- `Catalog/VariantOptionsFingerprint.cs` يحسب `OptionsHash` من معرّفات مجموعات وقيم الخيارات بعد ترتيبها، لا من `Label` أو أسماء الألوان. الفهرس الفريد `(ProductId, OptionsHash)` يمنع تكرار التركيبة.
- `VariantOptionValue` له مفتاح `(VariantId, GroupId)` ومفاتيح أجنبية مركّبة تمنع اختيار قيمة أو Variant من منتج آخر.
- `MediaAssets` يحفظ بيانات الملف ومفتاحه ورابطه فقط؛ لا توجد بايتات صورة أو فيديو في SQL Server.
- الأموال `decimal(18,2)`.

الجداول وmigrations موجودة كمصدر في `Data/Migrations/`؛ التحقق من التطبيق والرجوع تم على قاعدة مؤقتة واحدة، ولا توجد إعدادات اتصال دائم أو تطبيق على `KemraDev`، والفحوص لا تفتح اتصالًا.

## نموذج Identity

- `KemraDbContext` يرث `IdentityDbContext<ApplicationUser, ApplicationRole, int>` ويستدعي `base.OnModelCreating(modelBuilder)` قبل إعدادات Kemra؛ `ApplicationUser` و`ApplicationRole` بلا حقول مخصصة.
- المخطط `Version1` الافتراضي بأسماء `AspNet*`: `AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetRoleClaims`, `AspNetUserLogins`, `AspNetUserTokens`. لا يوجد `AspNetUserPasskeys` ولا إعداد `Version3`.
- `InventoryMovements.OrderId?` و`UserId?` يشيران إلى `Orders.Id` و`AspNetUsers.Id` بـ`DeleteBehavior.Restrict` والفهارس `IX_InventoryMovements_OrderId` و`IX_InventoryMovements_UserId`؛ لا يُضاف `ActorUserId` إلى `OrderEvents`.
- سُجّلت في الخطوة 1b من المرحلة 3 خدمات Identity (`AddIdentityCore<ApplicationUser>()`، `AddRoles<ApplicationRole>()`، `AddEntityFrameworkStores<KemraDbContext>()`، `AddSignInManager()`)، ومخططات Cookie/default على `IdentityConstants.ApplicationScheme` مع `401`/`403` بصيغة Problem Details، وسياسة `AdminOwnerOnly` بدور `Owner` فقط، و`UseAuthentication()`/`UseAuthorization()`. في الخطوة A رُفع `Password.RequiredLength` إلى 12، ويطبّق أمر `--provision-owner` الحد نفسه قبل أي كتابة.
- أُضيفت شريحة الدخول والخروج بـCookie مع CSRF وقفل Identity وrate limit لكل IP؛ الخروج محمي بـ`AdminOwnerOnly`. لا يوجد تسجيل عام أو bootstrap عبر HTTP، ولم يُختبر تسجيل دخول حقيقي على قاعدة منفصلة.
- في الخطوة B أصبح CSRF فلترًا مشتركًا `RequireCsrfFilter` للطرق `POST/PUT/PATCH/DELETE`، مع علامة `RequireCsrfMetadata` تُضاف عبر `RequireCsrf()` حتى يمكن اكتشاف أي endpoint unsafe بلا حماية. `MapAdminGroup` يطبّق `AdminOwnerOnly` والفلتر دفعة واحدة على `/api/v1/admin/catalog`، وتستند إليه `GET/POST /api/v1/admin/catalog/categories` بنفس المسار والأكواد. مسارات `auth` منفصلة؛ `login` يبقى متاحًا بدون جلسة، و`logout` محمي، وكلاهما يستخدم الفلتر. الفحوص تسمح تحت `auth` بأربعة مسارات معروفة بالاسم والطريقة فقط، وترفض أي مسار إداري جديد بلا سياسة أو علامة CSRF.
- في الخطوة C أُضيف `PUT /api/v1/admin/catalog/categories/{id}` و`DELETE /api/v1/admin/catalog/categories/{id}` إلى المجموعة نفسها. الـPUT استبدال كامل بجسم `AdminUpdateCategoryRequest` من خمسة حقول فقط؛ `isVisible` و`isComingSoon` مطلوبان صراحةً، وتُطبَّق قواعد slug/name/position نفسها قبل أي استعلام. الـDELETE يرفض التصنيف المستخدم (منتجات، بنرات، روابط product-collection عبر المنتجات، أو تصنيفات فرعية) بـ`409` عامة، ويرجع `404` للغائب و`204` عند النجاح. تكرار slug يبقى `409` عبر 2601/2627 بلا تفاصيل SQL، وبقية أخطاء الحفظ `503` عامة. لا يوجد تزامن: `Category` بلا `RowVersion`، ولم يُضف `If-Match` أو migration؛ آخر حفظ يكسب، وتأجيل التزامن موثق في `docs/BACKEND_ROADMAP.md`.
- في الخطوة D أُضيف `GET` و`POST` على `/api/v1/admin/catalog/collections` و`PUT` و`DELETE` على `/api/v1/admin/catalog/collections/{id}` إلى المجموعة المحمية نفسها. القائمة تعيد كل الكوليكشنات، بما فيها المخفية، بترتيب `Position` ثم `Id` وبـDTO محدد من ستة حقول بلا كيان EF. طلبات الإنشاء والتعديل تستخدم `AdminCreateCollectionRequest` و`AdminUpdateCollectionRequest` بخمسة حقول فقط؛ التحقق يطابق `nvarchar(128)` و`IX_Collections_Slug` الفريد و`CK_Collections_Position`، ويلزم ذكر `navigationEnabled` و`homeEnabled` صراحةً في `PUT` بينما يأخذان `true` في `POST` عند غيابهما. الـ`DELETE` يفحص `ProductCollections` و`Banners` ويرجع `409` عامة عند أي ارتباط، و`404` للغائب، و`204` عند الحذف. تكرار slug يبقى `409` عبر 2601/2627 بلا تفاصيل SQL، وبقية أخطاء الحفظ `503` عامة. لا تزامن هنا أيضًا: `Collection` بلا `RowVersion`، ولم يُضف `If-Match` أو migration؛ آخر حفظ يكسب، والتأجيل موثق في `docs/BACKEND_ROADMAP.md`. إدارة ربط `ProductCollection` مؤجلة إلى الخطوة E.

## نموذج البنرات

- `KemraDbContext` يعرّف `DbSet<Banner>` وجدول `Banners`؛ الكيان في `Models/Banner.cs`، ومصادر الـmigrations هي `Data/Migrations/20261126100543_AddBanners.cs` و`20261209130000_ExpandBannersForHeroContent.cs`؛ فحص قراءة فقط لاحق أكد تطبيق الـ13 Migration كلها على `KemraDev` (وجدول `Banners` فارغ عليها حالياً).
- حقول نصية اختيارية بأطوال: `Title` ‏256، `Subtitle` ‏1000، `Eyebrow` ‏60، `CtaLabel` ‏64، `CtaLink` ‏256، `AltText` ‏160. `MediaAssetId` مطلوب إلى `MediaAssets` (صورة أو فيديو)، و`PosterMediaAssetId?` اختياري إلى الجدول نفسه ولا يجوز أن يساوي `MediaAssetId`.
- الوجهة: `CategoryId?` XOR `CollectionId?` مع `CK_Banners_Destination_NotBoth` (لا اجتماع، والغياب مسموح لبنرات `CtaLink` الخالصة؛ وخدمة الأدمن تمنع اجتماع `CtaLink` مع أي وجهة مهيكلة وتفرض مساراً داخلياً آمناً). `Position` غير سالب وغير فريد، و`IsVisible` افتراضه `false`، وحقول عرض/جدولة (`Show*`، محاذاة، Overlay ‏0–100، ‏`StartsAt?`/`EndsAt?` بنافذة CHECK سليمة).
- أربعة FKs كلها بـ`DeleteBehavior.Restrict`، وفهارس غير فريدة تشمل `IX_Banners_IsVisible_Position` و`IX_Banners_Visibility_Window` (`IsVisible`,`StartsAt`,`EndsAt`)، إلى جانب `PK_Banners`.
- لا حقول `TargetType`/`TargetId` أو `Placement` أو بايتات ملفات. توجد واجهتا بنرات منفذتان في `Endpoints/BannerEndpoints.cs`: إدارة محمية Owner+CSRF (`/api/v1/admin/banners` CRUD مع ETag دون فرض `If-Match` في v1) وعامة (`GET /api/v1/catalog/banners` مرئي داخل الجدولة شاملة النهاية وبـrate limiting)، والرفع عبر Media API، والواجهة مربوطة بالصفحتين مع Fallback محلي عند فشل الطلب فقط.
- كون الـposter صورة وتوافقه مع نوع الوسيط الأساسي (Poster للفيديو فقط) منفّذ في خدمة الأدمن، لأنه لا يمكن فرضه بـCHECK عادي داخل `Banners` (يحتاج قراءة `MediaAssets.Kind`).

## نموذج إعدادات المتجر

- `KemraDbContext` يعرّف `DbSet<StoreSettings>` وجدول `StoreSettings`؛ الكيان في `Models/StoreSettings.cs`، ومصدر الـmigration هو `Data/Migrations/20261126103037_AddStoreSettings.cs`. لا يُدَّعى تطبيقها على `KemraDev` في هذه الجلسة؛ checks غير SQL على قاعدة مؤقتة سابقًا لا تثبت النشر، ولا بيانات seed.
- متجر واحد فقط: `Id` ثابت قيمته `1` مع `ValueGeneratedNever()` و`CK_StoreSettings_Singleton` (`[Id] = 1`)؛ لا أعمدة متاجر أو مستأجرين.
- `DefaultCurrencyCode` مطلوب `nchar(3)` بافتراض `EGP` في CLR وDB، دون CHECK أو قيد يمنع عملات أخرى؛ واجهة اختيار العملة مؤجلة لمرحلة ربط الإعدادات بالواجهة.
- `LowStockThreshold` مطلوب بين 1 و999 وافتراضه `4` عبر `CK_StoreSettings_LowStockThreshold`؛ إعداد عام مع `Available = OnHand - Reserved`. Admin Inventory + Store Settings يزامنان `adminCatalog.getLowStockThreshold` من API. لا يُخزَّن threshold في صفوف `Inventory`.
- `SupportEmail` مطلوب `nvarchar(256)`، و`FooterDescription?` اختياري `nvarchar(220)` حيث تعني القيمة الفارغة إخفاء الوصف. روابط `InstagramUrl` و`FacebookUrl` و`WhatsAppUrl` و`TikTokUrl` اختيارية `nvarchar(2048)`؛ القيمة الفارغة تخفي القناة، والقيمة غير الفارغة يجب أن تكون رابطًا مطلقًا `http` أو `https`.
- لا FKs ولا علاقات ولا فهارس عدا `PK_StoreSettings`، ولا حقول دفع أو أسرار أو `RowVersion`. لا row-level concurrency؛ last-save-wins. القيم الافتراضية القديمة للواجهة ليست بيانات seed. عند غياب الصف تُعاد قيم فارغة و`4` دون كتابة، وأول حفظ أدمن ينشئ `Id=1`.

## نموذج الخصومات

- `KemraDbContext` يعرّف `DbSet<Discount>` وجدول `Discounts`؛ الكيان في `Models/Discount.cs`، ومصدر الـmigration هو `Data/Migrations/20261126105638_AddDiscounts.cs` ولم يُطبَّق على `KemraDev`؛ التحقق تم على قاعدة مؤقتة فقط ولا يحتوي بيانات seed، ولم تعدَّل migrations سابقة.
- الخصم كود يُطبَّق مرة واحدة على `Subtotal` قبل الشحن والضرائب. `Orders.DiscountAmount` يحفظ المبلغ المطبَّق، و`Orders.DiscountCodeSnapshot?` يحفظ الكود المستخدم (`nvarchar(20)`، بلا FK أو فهرس لأن `RequestHash` لا يكشف الكود). `OrderItems.DiscountAmountSnapshot` يبقى لخصم البنود المؤجل بلا تغيير.
- `Code` مطلوب `nvarchar(20)`، وفريد عبر `IX_Discounts_Code`؛ التطبيع إلى uppercase والتحقق من 3–20 حرفًا/رقمًا/`-`/`_` في الخدمة، بينما يضمن `CK_Discounts_Code_Length` الطول في DB.
- `DiscountType` مطلوب بـ`percentage` أو `fixed`؛ `Value` مطلوب `decimal(18,2)` موجب، مع سقف 100 للنسبة ومنع تجاوز الخصم الثابت لـ`Subtotal`. `MinimumSubtotal` مطلوب `decimal(18,2)` بافتراض `0` وغير سالب.
- `StartsAt?` و`EndsAt?` من نوع SQL `date` بلا أوقات أو مناطق زمنية، **ويوم النهاية شامل** وفق تاريخ المتجر في مصر. الخدمة تحوّل نصوص `YYYY-MM-DD` إلى `DateOnly` وتقارن يوم المتجر بيوم النهاية.
- `IsActive` مطلوب وافتراضه `true` لمطابقة نموذج الأدمن الحالي. المبالغ بعملة المتجر الحالية بلا تحويل؛ تغيير `StoreSettings.DefaultCurrencyCode` يستلزم مراجعة أو إيقاف الأكواد النشطة.
- القيود الثمانية: الستة الأصلية `CK_Discounts_Code_Length` و`CK_Discounts_Type` و`CK_Discounts_Value_Positive` و`CK_Discounts_Percentage_Max` و`CK_Discounts_MinimumSubtotal_NonNegative` و`CK_Discounts_Date_Order`، و`CK_Discounts_UsageCount_NonNegative` و`CK_Discounts_MaxUsageCount_Positive`؛ لا FKs من `Discounts` نفسها ولا فهارس أخرى عدا الـPK وفهرس الكود الفريد، مع علاقة `Orders.DiscountId` الاختيارية (Restrict) وفهرسها `IX_Orders_DiscountId`. لا نطاقات منتجات/كوليكشن ولا حدود استخدام لكل عميل ولا أنواع متقدمة ولا حقول دفع أو أسرار.
- الحساب والتقريب النهائيان على الخادم: مرة واحدة إلى منزلتين عشريتين بـ`MidpointRounding.AwayFromZero` للمبالغ الموجبة. `AdminCatalogEndpoints` + `CatalogEndpoints` + Admin Discounts + checkout discounts متصلة؛ الخصم حسب المنتج/المجموعة والأنواع المتقدمة مؤجلة، بينما الحد الإجمالي للاستخدام منفذ (استهلاك ذري عند إنشاء الطلب واستعادة مرة واحدة عند الإلغاء) وترحيله مطبق على قاعدة الاختبار فقط.

## التشغيل

```sh
dotnet run --project Kemra.Api
```

المنفذ والبيئة في `Properties/launchSettings.json` (`http://localhost:5080`, `Development`). التفاصيل الكاملة في [`../README.md`](../README.md).

## ملاحظات

- كل المسارات تحت بادئة قابلة للإصدار `/api/v1`.
- CORS يقرأ `Cors:AllowedOrigins` من الإعدادات؛ البيئة الافتراضية لا تسمح بأي origin.
- `AllowedHosts: "*"` في `Development` من `appsettings.json`؛ `Production` يتطلب hosts صريحة وغير `*` عبر `AllowedHosts`؛ تحديد دومين `Production` قرار مفتوح في المرحلة 11، مع HTTPS redirection وHSTS وForwardedHeaders المفعلة في غير Development. حد الدخول المعتمد على IP يحتاج ضبط proxy صحيحًا خلف أي reverse proxy.
- لا أسرار ولا connection strings هنا، ولم يُضف إعداد دائم؛ يُمرَّر `ConnectionStrings:Kemra` لعملية التشغيل عند الحاجة فقط.
- تحقق Migrations: طُبقت السلسلة الكاملة (7) ورُجعت إلى `0` على `KemraMigrationCheck_20261126` ثم حُذفت القاعدة؛ `KemraDev` بقيت عند `20261125170935_InitialCatalog` مع 11 جدول كتالوج و5 صفوف `Audiences`. لا يسمح هذا التحقق بتطبيق migrations عليها. (سجل تاريخي أعلاه؛ في 9 ديسمبر 2026 تحقق قراءةً فقط أن قاعدة الاختبار `KemraMigrationCheck_20261126` موجودة وONLINE وتحمل الترحيلات الاثني عشر كلها و28 جدولًا شاملًا سجل الترحيلات — أما حالة `KemraDev` الحالية فغير مُتحقق منها ولم تُلمس.)
- أُضيفت لاحقًا: خدمة الخصومات وتطبيقها ورفع الوسائط وواجهات الطلبات وإدارة المخزون؛ وواجهات البنرات (Admin/Public) أُضيفت لاحقاً مع ربط الواجهة الأمامية؛ سُجّلت البنية الأساسية للمصادقة والسياسة في الخطوة 1b من المرحلة 3، وأُضيفت شريحة الدخول والخروج بـCookie وCSRF، بينما الصلاحيات التشغيلية للواجهات الإدارية ما زالت مؤجلة. واجهات قراءة الكتالوج أُضيفت مبكرًا ضمن عمل المرحلة 5 ولا تُحسب إنجازًا للمرحلة 2.

Total source migrations: 13 (last: `20261209130000_ExpandBannersForHeroContent`). The original count of 12 predates the banners expansion; a later read-only audit verified all 13 recorded in `KemraDev`'s `__EFMigrationsHistory` (no migration was created or applied by that audit). See `docs/BACKEND_ROADMAP.md` + `docs/BACKEND_DATA_MODEL.md` for current verification scope; re-read actual database history before any separately authorized migration.

## Current Implementation Status

- **Implemented:** catalog, media, inventory, order/checkout, discounts, admin, Store Settings, order-derived Customers/Analytics/Shipping, auth/security + safe frontend integration.
- **Tested:** in-place `dotnet build`, full `dotnet run --project backend/Kemra.Api.Tests`, `admin-kemra-http-e2e`, the `Kemra.Api.Tests` console harness, frontend lint, `npx vite build`, session checks + `npm test`. Actual command output is recorded in the session report; repo documentation does not claim remote CI.
- **Not Implemented:** customer accounts, carrier/tracking/refunds/notifications, external payment/shipping, advanced discounts, all-time analytics, real-time reports. (Hero Banners Admin/Public APIs are implemented; see «نموذج البنرات».)
- **Banners limitations:** legacy browser-local banners are retained only as a failure fallback pending a separately approved migration to server rows; the storefront Collection route (`/collection/:slug`) is implemented.
- **Pending External Integration:** existing `AddStoreSettings` migration + all others on a separately authorized applied database; production `ConnectionStrings`, `AllowedHosts`, `VITE_API_BASE_URL`, Data Protection + trusted infrastructure; SQL concurrency checks outside verified C-01/C-02 scope.
- **Pending Owner Decision:** migration of legacy browser-local banner data to server rows (separate approval; remodel/schema itself is implemented); RequestHash keyed HMAC vs SHA-256 + legacy key; Category `RowVersion`; StoreSettings `RowVersion`; shipping + analytics + customer scope; production `npm run build` `VITE_API_BASE_URL`.
- **Database Changes Required:** none created by the banners documentation update. Existing StoreSettings must already exist. The banners expansion migration was verified applied on `KemraDev` by a later read-only check; any future migration still needs separate authorization.
- **Known Limitations:** `ListAdminOrders` latest 200; current reports are not all-time; StoreSettings last-save-wins; C-01/C-02 concurrency verified on test SQL Server; other SQL concurrency + production runtime not verified; `npm run build` requires externally supplied `VITE_API_BASE_URL`.
