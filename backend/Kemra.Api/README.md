# Kemra.Api

ASP.NET Core 10 Web API (`net10.0`). يشمل المرحلة 1 وشرائح الكتالوج والمخزون ومخطط الطلبات وIdentity والبنرات وإعدادات المتجر والخصومات من المرحلة 2: إعداد EF Core لمزوّد SQL Server، و27 جدولًا في النموذج، مع 10 migrations مصدرية في `Data/Migrations/`. تحقق من السلسلة الكاملة على قاعدة مؤقتة ثم حُذفت، بينما لا يوجد إعداد اتصال دائم ولا تطبيق على `KemraDev`. سُجّلت البنية الأساسية للمصادقة والسياسة في الخطوة 1b، وأُضيفت شريحة دخول/خروج الأدمن بـCookie مع CSRF وقفل Identity وتحديد معدل محاولات الدخول؛ لم يُختبر تسجيل دخول حقيقي على قاعدة منفصلة، وتوجد الآن واجهات إدارة للمنتجات البسيطة والتصنيفات والكوليكشنات ورفع/استعراض الوسائط؛ إدارة Variants وخدمات الطلبات والمخزون والخصومات ما زالت غير مكتملة.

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

المستند مُفعّل في بيئة `Development` فقط، ويحتوي `GetHealth` وواجهات قراءة الكتالوج (`GetCatalogCategories`, `GetCatalogProducts`, `GetCatalogProductById`). لا واجهة Scalar/UI محليًا في هذه المرحلة.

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

- `KemraDbContext` يعرّف `DbSet<Banner>` وجدول `Banners`؛ الكيان في `Models/Banner.cs`، ومصدر الـmigration هو `Data/Migrations/20261126100543_AddBanners.cs` ولم يُطبَّق على `KemraDev`؛ التحقق تم على قاعدة مؤقتة فقط.
- `Title` مطلوب بطول 256، و`Subtitle?` بطول 1000، و`CtaLabel` مطلوب بطول 64. `MediaAssetId` مطلوب إلى `MediaAssets`، و`PosterMediaAssetId?` اختياري إلى الجدول نفسه ولا يجوز أن يساوي `MediaAssetId`.
- وجهة واحدة مطلوبة بالضبط: `CategoryId?` أو `CollectionId?` مع `CK_Banners_Destination_ExactlyOne` الذي يمنع غياب الوجهة أو اجتماعهما. `Position` غير سالب وغير فريد، و`IsVisible` افتراضه `false`.
- أربعة FKs كلها بـ`DeleteBehavior.Restrict`، وخمسة فهارس غير فريدة: `IX_Banners_MediaAssetId` و`IX_Banners_PosterMediaAssetId` و`IX_Banners_CategoryId` و`IX_Banners_CollectionId` و`IX_Banners_IsVisible_Position`، إلى جانب `PK_Banners`.
- لا حقول `TargetType`/`TargetId` أو جدولة أو `Placement` أو بايتات ملفات، ولا endpoints للبنرات ولا رفع وسائط ولا ربط بالواجهة.
- كون الـposter صورة وتوافقه مع نوع الوسيط الأساسي يحتاج تحققًا في خدمة الأدمن عند إضافتها؛ لا يمكن فرضه بـCHECK عادي بين `Banners` و`MediaAssets`.

## نموذج إعدادات المتجر

- `KemraDbContext` يعرّف `DbSet<StoreSettings>` وجدول `StoreSettings`؛ الكيان في `Models/StoreSettings.cs`، ومصدر الـmigration هو `Data/Migrations/20261126103037_AddStoreSettings.cs` ولم يُطبَّق على `KemraDev`؛ التحقق تم على قاعدة مؤقتة فقط ولا يحتوي بيانات seed.
- متجر واحد فقط: `Id` ثابت قيمته `1` مع `ValueGeneratedNever()` و`CK_StoreSettings_Singleton` (`[Id] = 1`)؛ لا أعمدة متاجر أو مستأجرين.
- `DefaultCurrencyCode` مطلوب `nchar(3)` بافتراض `EGP` في CLR وDB، دون CHECK أو قيد يمنع عملات أخرى؛ واجهة اختيار العملة مؤجلة لمرحلة ربط الإعدادات بالواجهة.
- `LowStockThreshold` مطلوب بين 1 و999 وافتراضه `4` عبر `CK_StoreSettings_LowStockThreshold`؛ إعداد عام يُستخدم لاحقًا مع `Available = OnHand - Reserved` ولا يُخزَّن في صفوف `Inventory`.
- `SupportEmail` مطلوب `nvarchar(256)`، و`FooterDescription?` اختياري `nvarchar(220)` حيث تعني القيمة الفارغة إخفاء الوصف. روابط `InstagramUrl` و`FacebookUrl` و`WhatsAppUrl` و`TikTokUrl` اختيارية `nvarchar(2048)`؛ التحقق المقبول مستقبلًا هو رابط مطلق `http` أو `https`.
- لا FKs ولا علاقات ولا فهارس عدا `PK_StoreSettings`، ولا حقول دفع أو أسرار أو تواريخ أو `RowVersion`. القيم الافتراضية الحالية للواجهة (`support@kemra.com`، وصف الفوتر، وروابط التواصل) موثقة في `docs/BACKEND_DATA_MODEL.md` ولا تُزرع في قاعدة البيانات؛ عند غياب الصف تُعاد من الخدمة دون كتابة، وأول حفظ أدمن ينشئ الصف.

## نموذج الخصومات

- `KemraDbContext` يعرّف `DbSet<Discount>` وجدول `Discounts`؛ الكيان في `Models/Discount.cs`، ومصدر الـmigration هو `Data/Migrations/20261126105638_AddDiscounts.cs` ولم يُطبَّق على `KemraDev`؛ التحقق تم على قاعدة مؤقتة فقط ولا يحتوي بيانات seed، ولم تعدَّل migrations سابقة.
- الخصم كود يُطبَّق مرة واحدة على `Subtotal` قبل الشحن والضرائب. `Orders.DiscountAmount` يحفظ المبلغ المطبَّق، و`Orders.DiscountCodeSnapshot?` يحفظ الكود المستخدم (`nvarchar(20)`، بلا FK أو فهرس لأن `RequestHash` لا يكشف الكود). `OrderItems.DiscountAmountSnapshot` يبقى لخصم البنود المؤجل بلا تغيير.
- `Code` مطلوب `nvarchar(20)`، وفريد عبر `IX_Discounts_Code`؛ التطبيع إلى uppercase والتحقق من 3–20 حرفًا/رقمًا/`-`/`_` في الخدمة المستقبلية، بينما يضمن `CK_Discounts_Code_Length` الطول في DB.
- `DiscountType` مطلوب بـ`percentage` أو `fixed`؛ `Value` مطلوب `decimal(18,2)` موجب، مع سقف 100 للنسبة ومنع تجاوز الخصم الثابت لـ`Subtotal`. `MinimumSubtotal` مطلوب `decimal(18,2)` بافتراض `0` وغير سالب.
- `StartsAt?` و`EndsAt?` من نوع SQL `date` بلا أوقات أو مناطق زمنية، **ويوم النهاية شامل** وفق تاريخ المتجر في مصر. الخدمة المستقبلية تحوّل نصوص `YYYY-MM-DD` إلى `DateOnly` وتقارن يوم المتجر بيوم النهاية.
- `IsActive` مطلوب وافتراضه `true` لمطابقة نموذج الأدمن الحالي. المبالغ بعملة المتجر الحالية بلا تحويل؛ تغيير `StoreSettings.DefaultCurrencyCode` يستلزم مراجعة أو إيقاف الأكواد النشطة.
- القيود الستة: `CK_Discounts_Code_Length` و`CK_Discounts_Type` و`CK_Discounts_Value_Positive` و`CK_Discounts_Percentage_Max` و`CK_Discounts_MinimumSubtotal_NonNegative` و`CK_Discounts_Date_Order`؛ لا FKs ولا فهارس أخرى عدا الـPK والفهرس الفريد. لا نطاقات منتجات/كوليكشن ولا حدود استخدام ولا أنواع متقدمة ولا حقول دفع أو أسرار.
- الحساب والتقريب النهائيان مسؤولية خدمة الطلبات لاحقًا: مرة واحدة إلى منزلتين عشريتين بـ`MidpointRounding.AwayFromZero` للمبالغ الموجبة، بما يطابق تقريب JavaScript الحالي. لا خدمة خصومات ولا endpoints ولا ربط بالواجهة في هذه الشريحة.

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
- تحقق Migrations: طُبقت السلسلة الكاملة (7) ورُجعت إلى `0` على `KemraMigrationCheck_20261126` ثم حُذفت القاعدة؛ `KemraDev` بقيت عند `20261125170935_InitialCatalog` مع 11 جدول كتالوج و5 صفوف `Audiences`. لا يسمح هذا التحقق بتطبيق migrations عليها.
- لم تُضف بعد: خدمة الخصومات أو تطبيقها ورفع الوسائط وواجهات الطلبات وإدارة المخزون وواجهات البنرات؛ سُجّلت البنية الأساسية للمصادقة والسياسة في الخطوة 1b من المرحلة 3، وأُضيفت شريحة الدخول والخروج بـCookie وCSRF، بينما الصلاحيات التشغيلية للواجهات الإدارية ما زالت مؤجلة. واجهات قراءة الكتالوج أُضيفت مبكرًا ضمن عمل المرحلة 5 ولا تُحسب إنجازًا للمرحلة 2.

Total source migrations: 10. Migrations after the original seven, including 20261201160000_AddCategoryAndProductIntegrityChecks and the two December 3 catalog migrations, are not verified on any live database; the previously documented target remains at seven applied migrations.
