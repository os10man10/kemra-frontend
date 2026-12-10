# Kemra Backend

هيكل ASP.NET Core Web API مستقل عن تطبيق React/Vite في جذر المستودع. يحتوي نموذج EF Core على 27 جدول تطبيق/هوية (+ جدول سجل الترحيلات) و13 migration مصدرية. آخر حالة موثقة لسجل `KemraDev` (4 ديسمبر 2026) هي تطبيق أول 10 migrations حتى `20261203131857_AddCategoryCollectionMedia`؛ migration `20261204153714_AddCategoryDescription` هي الحادية عشرة ولم تكن ضمن ذلك التحقق. يلزم إعادة قراءة سجل القاعدة قبل أي تطبيق جديد. قواعد التكامل المسماة `KemraMigrationCheck_20261126` و`Kemra_Phase1_Codex_20261204` كانت مؤقتة وتذكر السجلات أنها حُذفت؛ لا توجد قاعدة اختبار دائمة مؤكدة في التوثيق الحالي. لا تخلط بيانات اختبار أو ترحيلات غير متحققة مع `KemraDev`.

## المتطلبات

- .NET SDK 10.0.x (تم التحقق محليًا: `10.0.404`) مع ASP.NET Core Runtime 10.0.15 أو أحدث في نفس الإصدار الرئيسي.
- حزم EF Core/SQL Server و`Microsoft.AspNetCore.Identity.EntityFrameworkCore` بالإصدار `10.0.15`؛ استُعيدت من مصادر NuGet المهيأة.
- لا يحتاج البناء أو فحوص نموذج EF Core إلى SQL Server. فحوص endpoint الخاصة بالقراءة تتخطى بوضوح عند غياب `ConnectionStrings__Kemra`، وتفتح اتصالًا للقراءة فقط عند توفيره.

للتحقق من الإصدار:

```sh
dotnet --info
```

## التشغيل محليًا

من جذر المستودع:

```sh
cd backend
dotnet run --project Kemra.Api
```

- Health: `http://localhost:5080/api/v1/health`
- مستند OpenAPI: `http://localhost:5080/openapi/v1.json` (متاح في بيئة `Development` فقط)
- ملف الطلبات الجاهز: `Kemra.Api/Kemra.Api.http`

للبناء فقط:

```sh
dotnet build Kemra.Api/Kemra.Api.csproj
```

## الاختبار

```sh
cd backend
dotnet run --project Kemra.Api.Tests
```

المشروع `Kemra.Api.Tests` تطبيق console بدون حزم اختبار خارجية. يشغّل نفس خط أنابيب التطبيق على Kestrel بمنفذ ديناميكي، ويتحقق من `/api/v1/health` ومستند OpenAPI، ويفحص نموذج EF Core وبصمة خيارات الـVariant وبيانات وصف مخطط المخزون والطلبات وIdentity والبنرات والإعدادات والخصومات دون فتح اتصال. فحوص واجهات الكتالوج (المرحلة 5) تفحص شكل DTO والمسارات وSQL shape للقراءة؛ مجموعات SQL لا تعمل إلا بمتغير `KEMRA_ADMIN_CATALOG_TEST_CONNECTION` بعد اجتياز بوابة `SqlTestConnectionGate` (خادم وقاعدة محددان حرفيًا + TLS صريح + قائمة مفاتيح بيضاء)؛ وسلاسل الاتصال العامة تُصفَّر داخل منسّق الاختبار ولا تُستعمل أبدًا، وعند رفض البوابة تظهر أسطر `SKIP` بدل الفشل. فحوص المصادقة عبر HTTP تغطي CSRF والـcredentials في CORS وحدّ محاولات الدخول وسياسة الخروج، بلا اتصال بقاعدة بيانات. تستعمل تطبيقات Kestrel التي تحتاج HTTPS شهادة اختبار ذاتية التوقيع تُنشأ مؤقتًا في الذاكرة، ويقبلها عميل الاختبار فقط؛ لا تحتاج شهادة `dotnet dev-certs` ولا تغيّر مخزن ثقة Windows. أُضيف فحص منفصل على `http://127.0.0.1` في `Development` يثبت أن `GET /api/v1/admin/auth/csrf` يرد `200` وليس `500`، لأن الخادم المحلي يعمل على http بينما الإنتاج يبقى خلف HTTPS. يخرج برمز `0` عند النجاح و`1` عند الفشل. لا يوجد `dotnet test` لأن حزم `Microsoft.NET.Test.Sdk`/xUnit غير متوفرة في كاش NuGet المحلي.

الفحوص المضافة للكتالوج:

- نفس الخيارات بترتيب مختلف تعطي نفس `OptionsHash`، واختلاف معرّف قيمة أو مجموعة يغيّره.
- رفض قيمتين من نفس المجموعة في Variant واحد.
- فهرس فريد `(ProductId, OptionsHash)`، ومفتاح `(VariantId, GroupId)` يمنع تكرار مجموعة في Variant.
- مفاتيح أجنبية مركّبة تمنع اختيار قيمة أو Variant من منتج آخر.
- أعمدة الأموال `decimal(18,2)`، و`MediaAssets` بلا بايتات ملف.

فحوص شريحة المخزون:

- أنواع الحقول وقابليتها للـnull، والمفاتيح، وغياب عمود `Available`.
- FK إلى `Product` والـFK المركّب `(ProductId, VariantId) → Variants(ProductId, Id)`، وFK الحركات إلى `Inventory`.
- قيود `OnHand >= 0` و`Reserved >= 0` و`Reserved <= OnHand`.
- الفهارس الفريدة المفلترة لمستويَي المخزون ولـ`(BatchId, InventoryId)`، مع فحص شرط الفلتر.
- تطابق migration `AddInventory` والـsnapshot مع النموذج، وعدم وجود `OrderId`/`UserId` فيها.

فحوص شريحة الطلبات:

- أنواع المفاتيح Identity و`decimal(18,2)` و`nchar(64)` وrowversion، وثبات `OrderNumber` و`IdempotencyKey` كفهارس فريدة.
- المبالغ الخمسة غير السالبة، والحالات الثلاث بقيمها الأولية وقيود CHECK، و`Quantity > 0` في `OrderItems`.
- `OrderCustomerSnapshots.OrderId` كـPK/FK بلا Identity مع الحقول المطلوبة والاختيارية، وFKs بـ`Restrict` والـFK المركّب `(ProductId, VariantId) → Variants(ProductId, Id)`.
- حقول لقطة `OrderItems` المستقلة، وبيانات `OrderEvents` ووقتها، وبقاء migration `AddOrders` خاليًا من مراجع حركات المخزون.
- تطابق migration `AddOrders` والـsnapshot مع النموذج؛ الفحوص تقرأ ملفات المصدر فقط ولا تفتح اتصالًا.

فحوص شريحة Identity:

- وراثة `KemraDbContext` من `IdentityDbContext<ApplicationUser, ApplicationRole, int>`، وثبات مخطط `Version1`، ووجود الجداول السبعة وغياب `AspNetUserPasskeys`.
- مفاتيح `int` للمستخدم والدور، وعلامات concurrency، والمفاتيح المركّبة لجداول الـclaims/logins/roles/tokens، وأسماء الفهارس الثلاثة للقيم المُطبَّعة.
- العلاقات الداخلية المطلوبة بـCascade داخل `AspNet*` فقط، مع فهارس البحث الأربعة.
- مراجع `InventoryMovements.OrderId?`/`UserId?` بـ`Restrict` والفهارس، ومحتوى migration `AddAdminIdentity` بلا passkeys ولا بيانات ولا `ActorUserId`.

فحوص شريحة البنرات:

- `Banner` بمفتاح `int Identity`؛ الحقول النصية اختيارية بأطوال `Title` ‏256 و`CtaLabel` ‏64 و`Subtitle` ‏1000 و`Eyebrow` ‏60 و`CtaLink` ‏256 و`AltText` ‏160، وحقول عرض/جدولة (`Show*` افتراضها `true`، محاذاة `left/center/right`، ‏Overlay ‏0–100 افتراضه 48، و`StartsAt?`/`EndsAt?`)، بلا بايتات ملفات ولا وجهة `TargetType`/`TargetId`.
- `IsVisible` افتراضه `false` في النموذج والـmigration والـsnapshot.
- ستة قيود `CK_Banners_Position` و`CK_Banners_Destination_NotBoth` و`CK_Banners_Poster_NotPrimary` و`CK_Banners_ContentAlignment` و`CK_Banners_OverlayOpacity` و`CK_Banners_Schedule_Window`، وأربعة FKs كلها بـ`Restrict`، وفهارس تشمل (`IsVisible`,`Position`) و(`IsVisible`,`StartsAt`,`EndsAt`) عدا المفتاح الأساسي.
- عدم إضافة navigation عكسية إلى `MediaAsset` أو `Category` أو `Collection`.
- migration `AddBanners` تنشئ الجدول، و`ExpandBannersForHeroContent` تضيف حقول العرض والجدولة وتخفف قيد الوجهة، بلا بيانات seed، مع تطابق آخر designer والـsnapshot؛ والتحقق من نوع الـposter وتوافقه والوجهات منفذ في خدمة الأدمن.

فحوص شريحة إعدادات المتجر:

- `Id` ثابت قيمته `1` مع `ValueGeneratedNever()` و`CK_StoreSettings_Singleton`، وغياب أي قيد يحصر العملات أو أي CHECK للعملة.
- أنواع وأطوال `nchar(3)` و`nvarchar(256)` و`nvarchar(220)` و`nvarchar(2048)`، والقيم الافتراضية `EGP` و`4` في النموذج والـmigration والـsnapshot.
- `CK_StoreSettings_LowStockThreshold` بشرط بين 1 و999، وغياب FKs أو navigations أو فهارس عدا الـPK.
- غياب حقول الدفع أو الأسرار أو تعدد المتاجر أو `RowVersion` أو `Available`.
- migration `AddStoreSettings` تنشئ جدول `StoreSettings` فقط و`Down` يحذفه فقط، بلا seed أو تعديل جداول سابقة، مع تطابق آخر designer والـsnapshot.

فحوص شريحة الخصومات:

- `Discount` بمفتاح `int Identity`، و`Code` مطلوب `nvarchar(20)` مع فهرس فريد `IX_Discounts_Code`، و`DiscountType` مطلوب `nvarchar(16)`، و`Value` و`MinimumSubtotal` بـ`decimal(18,2)`؛ الافتراضات `IsActive = true` و`MinimumSubtotal = 0` و`UsageCount = 0` مع `MaxUsageCount` اختياري (NULL = غير محدود)، والتواريخ `date?` بلا أوقات أو مناطق زمنية.
- القيود الثمانية مغطاة بفحص مستقل لكل واحد: `CK_Discounts_Code_Length` و`CK_Discounts_Type` و`CK_Discounts_Value_Positive` و`CK_Discounts_Percentage_Max` و`CK_Discounts_MinimumSubtotal_NonNegative` و`CK_Discounts_Date_Order` و`CK_Discounts_UsageCount_NonNegative` و`CK_Discounts_MaxUsageCount_Positive`، مع فحص أن العدد ثمانية بالضبط.
- لا FKs من جهة `Discounts` نفسها ولا navigations خارجية ولا فهارس أخرى عدا الـPK وفهرس الكود الفريد وفهرس `IX_Orders_DiscountId` على الطلبات، وغياب حقول النطاق أو حدود الاستخدام لكل عميل أو العملات أو الدفع أو الأسرار أو `RowVersion`؛ والحد الإجمالي الوحيد هو `MaxUsageCount` الاختياري.
- `Orders.DiscountCodeSnapshot?` بطول 20 لقطة تاريخية، و`Orders.DiscountId?` علاقة Restrict اختيارية إلى `Discounts` (NULL للطلبات التاريخية) مع فهرس `IX_Orders_DiscountId`، مع بقاء `OrderItems.DiscountAmountSnapshot` كما هو.
- migration `AddDiscounts` تضيف جدول `Discounts` وعمود `Orders.DiscountCodeSnapshot` فقط، و`Down` يحذف العمود ثم الجدول، بلا seed أو تعديل migrations سابقة. وتضيف `20261209120000_AddDiscountUsageLimit` أعمدة الاستخدام وقيودها وعلاقة `DiscountId` فقط، مطبقة على قاعدة الاختبار `KemraMigrationCheck_20261126` وحدها (لا على الإنتاج)، مع تطابق آخر designer والـsnapshot.

فحوص المخزون والطلبات وIdentity والبنرات والإعدادات والخصومات تغطي هذه القيود والفهارس، وتغطي فحوص الكتالوج الآن بيانات نموذج EF Core: 16 قيد CHECK و22 فهرسًا و12 مفتاحًا أجنبيًا، بما في ذلك المفاتيح الأساسية البديلة (principal keys) وسلوك الحذف؛ وهي فحوص بيانات وصفية للنموذج فقط لا تثبت فرض القيود في قاعدة بيانات حية. أما التحقق من التطبيق والرجوع فتم في سلسلة تحقق منفصلة على قاعدة مؤقتة واحدة، لا ضمن فحوص smoke ولا على `KemraDev`.

## تحقق Migrations والبنية الأساسية للمصادقة

- طُبقت السلسلة على قواعد اختبار مؤقتة موثقة ثم حُذفت تلك القواعد؛ أسماء الاختبار التاريخية موضحة في مقدمة هذا الملف. لا يوجد في التوثيق ما يثبت وجود قاعدة اختبار دائمة الآن.
- آخر قراءة موثقة لـ`KemraDev` بتاريخ 4 ديسمبر 2026 وجدت أول 10 migrations حتى `20261203131857_AddCategoryCollectionMedia`. migration `20261204153714_AddCategoryDescription` موجودة في المصدر، لكن لم تكن مطبقة بحسب ذلك السجل. حالة قاعدة البيانات اليوم غير مؤكدة حتى تنجح قراءة مباشرة جديدة؛ لا تُطبّق migration عليها اعتمادًا على ملفات المصدر أو health check وحدهما.
- المرحلة 3/الخطوة 1b: سُجّلت خدمات Identity ومخططات Cookie وسياسة `AdminOwnerOnly` و`UseAuthentication()`/`UseAuthorization()`. أُضيفت شريحة `GET/POST /api/v1/admin/auth/{csrf,login,logout}` مع CSRF عبر `X-CSRF-TOKEN`، وقفل Identity، وrate limit للدخول، وCORS بـcredentials لل origins المصرح بها فقط؛ الخروج محمي بـ`AdminOwnerOnly`. فحوص HTTP تغطي CSRF وCORS والـ429 والخروج لغير Owner وغياب التسجيل العام دون قاعدة بيانات. مؤجل: اختبار الدخول الحقيقي على قاعدة منفصلة، واستعادة كلمة المرور و2FA وendpoints إدارية أخرى.
- المرحلة 3/الخطوة A (إصلاحات أمان، مُنفَّذة، مع إصلاح كوكي Development): `SecurePolicy=SameAsRequest` لكوكي antiforgery وكوكي الدخول في Development لأن الخادم المحلي على http، و`Always` في غير Development لأن الإنتاج خلف HTTPS؛ و`ExpireTimeSpan` بـ8 ساعات مع `SlidingExpiration`، و`Password.RequiredLength=12` مع فحص مطابق في `AdminOwnerProvisioning`، وتجزئة وهمية عند إيميل غير معروف لإقارب زمن الرد دون تغيير رسالة `401` العامة. فحص منفصل يثبت أن `GET .../csrf` على http في Development يرد `200` وليس `500`؛ وتنبيه CodeQL على سطر Development مقصود ويُغلق بـ`Dismiss` بالسبب `used in tests/dev only`. `AllowedHosts: "*"` في Development، وProduction يتطلب hosts صريحة غير `*`، وتحديد دومين Production وتأكيد HTTPS فيه مؤجلان للمرحلة 11 مع HTTPS redirection وHSTS وForwardedHeaders المفعلة في غير Development؛ حد الدخول المعتمد على IP يحتاج ضبط proxy صحيحًا. لا يوجد اختبار دخول حقيقي بمخزن Identity بعد.
- المرحلة 4/الخطوة B (مجموعة الأدمن المحمية وفلتر CSRF موحّد، مُنفَّذة): `RequireCsrfFilter` يتحقق من antiforgery للطرق غير الآمنة ويرجع نفس `400`، وعلامة `RequireCsrfMetadata` تُضاف معه عبر `RequireCsrf()`. `MapAdminGroup` يطبّق `AdminOwnerOnly` والفلتر لمجموعة `/api/v1/admin/catalog`؛ endpoints التصنيفات نُقلت إليه بلا تغيير مسارات أو أكواد. `login` و`logout` يستخدمان الفلتر دون تغيير السلوك، و`login` يبقى بلا جلسة. فحوص `EndpointDataSource` تسمح تحت `auth` بالمسارات الأربعة المعروفة بالاسم والطريقة فقط، وترفض أي unsafe endpoint بلا علامة CSRF، مع فحص سلبي بتطبيق اختباري يثبت أن الحارس يفشل عند إضافة مسار غير محمي.
- المرحلة 4/الخطوة C (التصنيفات، إكمال، مُنفَّذة): `PUT /api/v1/admin/catalog/categories/{id}` بجسم كامل من خمسة حقول فقط وبنفس قواعد تحقق الإنشاء، و`DELETE /api/v1/admin/catalog/categories/{id}` يسمح فقط بالتصنيف غير المستخدم وإلا `409` عامة؛ الظهور والترتيب يتغيران عبر الـPUT. الغائب `404`، وتكرار slug `409` عبر 2601/2627 بلا تفاصيل SQL، وأي حفظ آخر يفشل بـ`503` عامة. المساران داخل المجموعة المحمية ويمران بحارس الصلاحية وعلامة CSRF. فحوص SQL الحقيقية لـ200/201/204/409/404 متخطاة ما لم تُضبط `KEMRA_ADMIN_CATALOG_TEST_CONNECTION` على قاعدة الاختبار الموثقة. لا يوجد `RowVersion` لـ`Category` ولم يُضف تزامن أو migration أو `If-Match`؛ آخر حفظ يكسب، وتأجيل التزامن موثق في `docs/BACKEND_ROADMAP.md`.
- المرحلة 4/الخطوة D (الكوليكشنات، مُنفَّذة): `GET` و`POST` على `/api/v1/admin/catalog/collections` و`PUT` و`DELETE` على `/{id}` داخل المجموعة المحمية نفسها. القائمة بترتيب `Position` ثم `Id` وبكل الكوليكشنات. DTO محدد بلا `Id` أو كيان EF؛ slug بنمط التصنيفات وحد 128، name حد 128، position غير سالب، والبوليان مطلوبان صراحةً في `PUT` ويأخذان افتراض `true` في `POST`. الـDELETE يرفض المرتبط بمنتج أو بنر بـ`409` عامة، والغائب `404`، والنجاح `204`؛ تكرار slug `409` عبر 2601/2627 بلا تفاصيل SQL، وبقية أخطاء الحفظ `503`. فحوص SQL الحقيقية متخطاة ما لم تُضبط `KEMRA_ADMIN_CATALOG_TEST_CONNECTION` على قاعدة الاختبار الموثقة. لا `RowVersion` ولا `If-Match` ولا migration للكوليكشنات؛ آخر حفظ يكسب. ربط المنتجات بالكوليكشنات مؤجل إلى الخطوة E.

## البنية

| المسار | الغرض |
|---|---|
| `Kemra.Api/` | تطبيق ASP.NET Core Web API، الهدف `net10.0`. |
| `Kemra.Api/Program.cs` | نقطة الدخول. |
| `Kemra.Api/KemraApi.cs` | بناء التطبيق وخط الأنابيب المشترك مع الاختبار، وتسجيل `KemraDbContext`. |
| `Kemra.Api/Data/KemraDbContext.cs` | نموذج EF Core وعلاقات الكتالوج والمخزون والطلبات والبنرات والإعدادات والخصومات وIdentity وقيودها عبر Fluent API. |
| `Kemra.Api/Catalog/VariantOptionsFingerprint.cs` | حساب `OptionsKey`/`OptionsHash` من معرّفات القيم لا من أسماء العرض. |
| `Kemra.Api/Models/` | كيانات الكتالوج والمخزون والطلبات والبنرات والإعدادات والخصومات، و`ApplicationUser`/`ApplicationRole`. |
| `Kemra.Api/Endpoints/HealthEndpoints.cs` | endpoint الصحة تحت `/api/v1`. |
| `Kemra.Api/appsettings*.json` | إعدادات Development / Testing / Production. |
| `Kemra.Api.Tests/` | اختبار Smoke وفحوص النموذج بدون حزم إضافية. |

## الإعدادات والصلاحية

- `Cors:AllowedOrigins` في `appsettings.Development.json` يسمح فقط بمنافذ Vite المحلية (`5173`، `4173`). في `Testing` و`Production` القائمة فارغة.
- لا توجد أسرار أو connection strings في المستودع، ولم تُضف إعدادات دائمة. مزوّد SQL Server مُهيّأ، ويُمرَّر `ConnectionStrings:Kemra` لعملية التشغيل عند الحاجة فقط. واجهات الكتالوج العامة تقرأ قاعدة البيانات عند توفير الاتصال؛ فحوص النموذج نفسها لا تفتح اتصالًا.
- مستند OpenAPI مُنشر في `Development` فقط؛ لا واجهة Scalar/UI في هذه المرحلة.

## النطاق الحالي

- مسارات عامة: `GET /api/v1/health`، وواجهات قراءة الكتالوج `GET /api/v1/catalog/categories` و`GET /api/v1/catalog/products` و`GET /api/v1/catalog/products/{id}` (أُضيفت مبكرًا ضمن المرحلة 5، ولا تُحسب ضمن المرحلة 2).
- شكل أخطاء موحد وتسجيل افتراضي.
- نموذج كتالوج EF Core: `Audiences`, `Categories`, `Collections`, `Products`, `ProductCollections`, `ProductOptionGroups`, `ProductOptionValues`, `Variants`, `VariantOptionValues`, `MediaAssets`, `ProductImages` — 11 جدولًا، مع migration مصدرية في `backend/Kemra.Api/Data/Migrations/20261125170935_InitialCatalog.cs`. وجود الملف لا يثبت تطبيقه على `KemraDev` حاليًا.
- شريحة مخطط المخزون: `Inventory` و`InventoryMovements` مع علاقاتهما وقيود `CHECK` والفهارس المفلترة، ومigration مصدرية في `backend/Kemra.Api/Data/Migrations/20261126085452_AddInventory.cs`. وجود الملف لا يثبت تطبيقه على `KemraDev` حاليًا. نُفِّذت مسارات إدارة المخزون وحجز checkout وكتابة الحركات: كل تغيير فعلي في `OnHand` يسجّل `InventoryMovements` بقيم قبل/بعد (السبب `AdminAdjustment` أو `InitialStock` للمخزون الافتتاحي)؛ لا حركة عند عدم التغيير؛ التعديلات الإدارية لا تغيّر `Reserved`؛ ويُفرض `OnHand >= Reserved` للمنتج البسيط وللـVariants في كل الحالات. دفعة `/inventory/adjustments` تتحقق كاملة ثم تُحفظ في معاملة واحدة مع rollback صريح؛ التعارض التزامني في المخزون 409 وفي تعديل المنتج 412، وتعارض القيد الفريد يُصنَّف بالفهرس المحدد (SEO/‏Variant/‏Inventory) مع التقاط التزامن قبله دائمًا، وغيره من 2601/2627 يسقط لتعارض فريد محايد، وأي فشل قاعدة بيانات آخر 503. حالة التحقق: نجحت السيناريوهات الثمانية الأصلية من `h01-inventory-sql` في تشغيل SQL سابق مصرح به، وشُغّلت الستة الإضافية في 9 ديسمبر 2026 ضمن `h01-inventory-sql` (14/14 ناجحة) — نتيجتها مثبتة ضمن نطاق قاعدة الاختبار. والـrollback عند فشل قاعدة البيانات أثناء الحفظ غير مثبت حتميًا (لا خطاف حقن آمن؛ المُثبت هو ذرية التحقق-قبل-التطبيق وتوصيلات فحوص الوحدة)، ولا تثبت هذه الفحوص جاهزية إنتاجية. أُضيفت مراجع `OrderId`/`UserId` إلى `InventoryMovements` في migration Identity مع FK بـ`Restrict`؛ حركات الطلب تكتب `OrderId`، بينما `UserId` لم يُسجل من كل callers.
- شريحة مخطط الطلبات: `Orders`, `OrderCustomerSnapshots`, `OrderItems`, `OrderEvents` مع علاقاتها وقيود `CHECK` وفهارسها الفريدة، ومigration مصدرية في `backend/Kemra.Api/Data/Migrations/20261126091354_AddOrders.cs`. وجود الملف لا يثبت تطبيقه على `KemraDev` حاليًا. منفّذة تشغيليًا: checkout للضيف (COD) مع حجز/تحرير مخزون ومنطق idempotency؛ بلا إشعارات أو دفع إلكتروني. `CurrencyCode` بطول 3 والافتراض `EGP` يحدده التطبيق، و`RequestHash` بطول 64 بلا أسرار أو كود حساب بعد، وقواعد انتقال الحالات وتسجيل الأحداث تُضاف لاحقًا. لا يوجد عمود طريقة دفع بعد.
- شريحة مخطط Identity: `AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetRoleClaims`, `AspNetUserLogins`, `AspNetUserTokens` بمخطط `Version1` ومفتاح `int`، ومigration مصدرية في `backend/Kemra.Api/Data/Migrations/20261126094417_AddAdminIdentity.cs`. وجود الملف لا يثبت تطبيقه على `KemraDev` حاليًا. لا صفوف مستخدمين أو أدوار ولا تسجيل دخول حقيقي؛ سُجّلت البنية الأساسية للمصادقة والسياسة في الخطوة 1b.
- شريحة البنرات: `Banners` بكيان `Banner` و`DbSet<Banner>`، و4 FKs بـ`Restrict`، وستة قيود CHECK، وفهارس تشمل (`IsVisible`,`Position`) و(`IsVisible`,`StartsAt`,`EndsAt`)، وmigrations مصدرية `20261126100543_AddBanners.cs` و`20261209130000_ExpandBannersForHeroContent.cs`. واجهتا Admin (CRUD محمي Owner+CSRF مع ETag) وPublic (`GET /api/v1/catalog/banners` مرئي ومُجدوَل شامل النهاية وبـrate limiting) منفذتان في `BannerEndpoints.cs` ومربوطتان بصفحة الإدارة وHeroSlider مع Fallback محلي عند فشل الطلب فقط؛ التحقق من الـposter/الوسائط/الوجهات منفذ في خدمة الأدمن. فحص قراءة فقط لاحق أكد تطبيق الـ13 Migration كلها على `KemraDev` وجدول `Banners` فارغاً عليها حالياً.
- شريحة إعدادات المتجر: `StoreSettings` بكيان `StoreSettings` و`DbSet<StoreSettings>`، وصف واحد بـ`Id = 1` ثابت مع `ValueGeneratedNever()` و`CK_StoreSettings_Singleton`، و`DefaultCurrencyCode` بـ`nchar(3)` وافتراض `EGP` بلا قيد يحصر العملات، و`LowStockThreshold` بين 1 و999 وافتراضه 4، و`SupportEmail` مطلوب بطول 256، و`FooterDescription?` بطول 220، وأربعة روابط اختيارية بطول 2048، ومigration مصدرية في `backend/Kemra.Api/Data/Migrations/20261126103037_AddStoreSettings.cs`. لا FKs ولا فهارس إضافية ولا seed. توجد خدمة `StoreSettingsEndpoints` وربط واجهة كامل، وPUT استبدال كامل كما في خارطة الطريق. القيم الافتراضية الحالية للواجهة موثقة في `docs/BACKEND_DATA_MODEL.md` دون زرعها في قاعدة البيانات.
- شريحة الخصومات: `Discounts` بكيان `Discount` و`DbSet<Discount>`، وكود مطلوب `nvarchar(20)` فريد بطول 3–20 بعد التطبيع في الخدمة، ونوع `percentage` أو `fixed` وقيمة موجبة وحد أدنى افتراضه 0، وتاريخان `date?` بيوم نهاية شامل وفق تاريخ المتجر في مصر، و`IsActive` افتراضه `true`، وثمانية قيود CHECK (الأخيران لحد الاستخدام الإجمالي) ومigration مصدرية في `backend/Kemra.Api/Data/Migrations/20261126105638_AddDiscounts.cs` تتبعها `20261209120000_AddDiscountUsageLimit` مطبقة على قاعدة الاختبار `KemraMigrationCheck_20261126` فقط ولم تُطبق على الإنتاج. تضيف الـmigration الأساسية أيضًا `Orders.DiscountCodeSnapshot?` بطول 20؛ والطلبات الجديدة تحمل `Orders.DiscountId?` بعلاقة Restrict إلى الخصم وفهرس `IX_Orders_DiscountId`، وتظل اللقطة النصية تاريخية. الخصم على `Subtotal` قبل الشحن والضرائب، و`OrderItems.DiscountAmountSnapshot` يظل كما هو لخصم البنود المؤجل. توجد خدمة خصومات كاملة وربط واجهة (أدمن وسلة)، والحد الإجمالي للاستخدام منفذ (بلا حدود لكل عميل وبلا نطاقات منتجات/كوليكشن)، ولا seed.
- **نواقص المرحلة 2 (غير منفذة):** لا شيء من جداولها. لا يُنشأ جدول `Customers`؛ الشراء كضيف وبيانات العميل تُحفظ في لقطة الطلب `OrderCustomerSnapshots`. البنية الأساسية للمصادقة والسياسة منفذة في الخطوة 1b من المرحلة 3؛ وتسجيل الدخول الفعلي وحماية الـendpoints الإدارية منفّذتان (Owner cookie + CSRF).
- **حالة حالية (محدثة):** رفع الوسائط وربط الواجهة الأمامية منفذان (Media + Banners)، وتقارير فحص قراءة لاحقة تؤكد الـ13 Migration مطبقة على `KemraDev` (تاريخياً كان التحقق الأول على قاعدة مؤقتة). فحوص المخزون والطلبات وIdentity والبنرات والإعدادات والخصومات تغطي مخططاتها، وتغطي فحوص الكتالوج بيانات نموذج EF Core لكل قيوده الـ16 وفهارسه الـ22 ومفاتيحه الأجنبية الـ12، بما في ذلك المفاتيح الأساسية البديلة (principal keys) وسلوك الحذف؛ وهي فحوص بيانات وصفية للنموذج لا تثبت نطاق الفرض في قاعدة حية، ولا يوجد إعداد اتصال دائم موثق هنا.

Total source migrations: 13 (the count of 12 predates the banners expansion migration). The latest documented read of `KemraDev` on December 4, 2026 found the first 10 applied through `20261203131857_AddCategoryCollectionMedia`; `20261204153714_AddCategoryDescription` was not applied at that verification. A later read-only audit verified all 13 recorded in `KemraDev`'s `__EFMigrationsHistory`, including `20261209130000_ExpandBannersForHeroContent`. Re-read live migration history before applying anything. Historical integration-test databases were temporary and are documented as deleted; no persistent test database is confirmed by that older note (disposable banners integration databases from Phase 2E-2b/2E-3 were intentionally retained).

---

## 2026-12-07 Hardening Batch

### Task 1 — Category DELETE shared-context safety

- Keeps Category DELETE reference checks sequential + short-circuiting on one scoped `KemraDbContext`, with no `Task.WhenAll`. SQL Server **547** foreign-key failures (`DbUpdateException` or `SqlException`, including race-at-commit) map to the existing generic **409 `CategoryInUse()`**; other failures retain **503**; no API route/status additions and no migration.
- `AdminCatalogEndpointChecks` adds no-database source checks. SQL checks are not claimed: `KEMRA_ADMIN_CATALOG_TEST_CONNECTION` + `admin-category-sql` were not supplied; `KemraDev` was not read or modified.

### Task 2 — Security-stamp + current-Owner session invalidation

- `KemraApi` registers `ISecurityStampValidator`→`SecurityStampValidator<ApplicationUser>`, `SecurityStampValidatorOptions.ValidationInterval=5m`, and a cookie `OnValidatePrincipal` pipeline that runs framework `SecurityStampValidator.ValidatePrincipalAsync` plus Kemra per-request validation. Kemra rechecks current user, lockout, `Owner`, claims reconstruction and matching security stamp on every request. Existing `OnRedirectToLogin`, `OnRedirectToAccessDenied`, routes/status contracts and CSRF remain.
- Changed passwords/security stamps, deleted/locked-out users, revoked `Owner`, rejected stamps and store errors fail closed; session-level rejection is **401**. An already authenticated principal reaching `OwnerOnly` without `Owner` receives **403** at endpoint authorization. (Task 2 session invalidation does not reuse an old `Owner` cookie claim.)
- `logout` calls `SignOutAsync`, then `UpdateSecurityStampAsync(user)`. Failed `IdentityResult`/store errors return existing **503**; success remains **200**. **Logout logs the Owner out of all devices**, invalidating every captured copy of the old cookie; other tabs/browsers/devices must sign in again. Current browser sign-out alone would not revoke replayed cookies; stamp rotation does.
- Checks cover validator registration + interval, event hooks, current `Owner`, matching stamp, revocation/lockout/missing user/store failure, logout ordering contracts, and replayed-cookie rejection where covered by `KemraHttpE2EChecks`. No migration.

### Task 3 — Persistent shared Data Protection keys

- `AddDataProtection().SetApplicationName("Kemra")`. `PersistKeysToFileSystem` reads **`DataProtection:KeysDirectory`**; **`DataProtection:KeyStoragePath`** remains a legacy alias. Supply paths only through environment variables, user secrets or secure deployment configuration; repository value is an empty placeholder. No real directory or key material is committed.
- In any environment other than **Development** or **Testing**, missing keys-directory configuration throws at startup. Separately registered persistent key storage is accepted; the repository's `SmokeDataProtectionStartup` test-only `PersistKeysToFileSystem` + `SetApplicationName`, triggered by **`KEMRA_SMOKE_DP_KEY_DIRECTORY`**, uses `KEMRA_SMOKE_DP_KEY_DIRECTORY`, requires `ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=Kemra.Api.Tests`, and remains compatible. Full smoke checks verify `KEMRA_SMOKE_DP_KEY_DIRECTORY`, smoke persistence and key creation; `SmokeIsolationChecks` cleans temporary keys. It is not production key custody.
- `appsettings.Production.json` contains empty `KeysDirectory`, legacy `KeyStoragePath`, `ApplicationName=Kemra`. Production must provide `KeysDirectory`, a secured persistent **shared** directory, restricted permissions, backups, key encryption/protection (DPAPI/certificate/cloud key protection as a separately approved provider), retention/rotation, and verified restart/multi-instance sharing. Framework `No XML encryptor configured` warning means keys are currently persisted unencrypted. **Final storage provider = Decision; no provider package added.** No migration.

### Task 4 — Chained login rate limiting; lockout-DoS **Decision** not implemented

- `POST /api/v1/admin/auth/login` retains **5/minute per IP** and adds **30/minute globally across IPs**, one-minute fixed windows, no queue, **429**, using `PartitionedRateLimiter.CreateChained`. Non-login routes receive conditional no-op partitions. The `AdminLogin` policy marker remains; it is a no-op because the chained `GlobalLimiter` owns acquisition. Failed/rejected attempts reaching login count; `GuestCheckout` unaffected. `LoginRateLimitingChecks` tests per-IP/global rejection, one-minute wiring, global installation and route isolation; existing HTTP test checks 429. Reverse proxies need correctly configured `X-Forwarded-For`.
- Existing Identity lockout remains **5 failed attempts / 5 minutes**. A person who knows the Owner email can trigger lockout DoS; nothing in Task 4 fixes it. **Project-owner options:** **(1)** 2FA/MFA plus lockout/recovery redesign; **(2)** progressive exponential backoff instead of hard lockout + global/per-IP/per-account limits + Owner recovery; **(3)** per-email rate limiting, tuned to avoid itself becoming a lockout DoS, preferably with 2FA/progressive delays/recovery. **No 2FA, per-email limit, progressive delay, lockout changes or recovery workflow was added.**

### Task 5 — Security headers + Production allowed hosts

- All responses receive `X-Content-Type-Options:nosniff`, `X-Frame-Options:DENY`, `Referrer-Policy:no-referrer`. `/api/v1/admin/*`, case-insensitive, receives `Cache-Control:no-store`. Headers are applied before `UseExceptionHandler`, including generated error/auth/rate-limit responses; existing admin no-store blocks are retained. `SecurityHeadersChecks` covers success/error/401/404/429-style wiring, admin/public cache behavior, baseline policy checks and header registration.
- `Production` startup rejects `AllowedHosts` null/empty/wildcard/`*`/`?`, `*.`, or any `*`/`?` with explicit instructions to configure explicit hosts. `appsettings.json` `*` is Development inheritance; `appsettings.Production.json` has `AllowedHosts=""`, **not an invented domain**. Deployment must set real hosts. No route/status changes.
- **Phase 11 / transport note:** requested deferral says not to enable HTTPS redirection, HSTS or ForwardedHeaders; current repository already enables HTTPS redirection + HSTS + `X-Forwarded-For`/`X-Forwarded-Proto` in non-Development with loopback-only trust + optional `KnownProxies`/`KnownNetworks`. Nothing new was enabled in Task 5. Phase 11 items remain open externally: real domain, TLS termination/certificates, trusted proxies/networks, HSTS rollout and actual-host checks. HTTPS/HSTS/ForwardedHeaders configuration was not weakened.

### Task 6 — Public catalog bounds + per-IP rate limiting

- `GET /api/v1/catalog/products` rejects over-limit `search` (**100**), `categorySlug` (**128**), `collectionSlug` (**128**), `audienceCode` (**128**) with **400 `ValidationProblem` before any query**; empty/whitespace keeps existing semantics. Constants are in `CatalogQueries`.
- **All `/api/v1/catalog/*`** reads use `CatalogPublic`: **120 requests/minute per remote IP**, one-minute fixed window, no queue, **429**. Per-IP partition key is `RemoteIpAddress` or `unknown`, shared with the app's trusted forwarded-header configuration. No query allowlist/schema changes; no API routes removed. `CatalogProtectionChecks` covers constants, per-field validation, no-database rejection, route metadata, **120 + 429** per-IP boundary; Task 4 checks non-login separation. Correct `X-Forwarded-For` reverse-proxy configuration remains required.
