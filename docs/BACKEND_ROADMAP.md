# خريطة تنفيذ الباك إند لمتجر Kemra

**الحالة:** المرحلة 1 موجودة؛ نُفّذت من المرحلة 2 شريحة كتالوج من 11 جدولًا وشريحة مخزون من جدولين (`Inventory` و`InventoryMovements`) وشريحة مخطط طلبات من 4 جداول (`Orders`, `OrderCustomerSnapshots`, `OrderItems`, `OrderEvents`) وشريحة Identity من 7 جداول وشريحة `Banners` من جدول واحد وشريحة `StoreSettings` من جدول واحد وشريحة `Discounts` من جدول واحد مع 10 migrations مصدرية. تحقّق في 4 ديسمبر 2026 أن الـ10 migrations مطبقة على `KemraDev`؛ واختُبرت السلسلة الكاملة أيضًا على قاعدة LocalDB مؤقتة ثم أزيلت. المرحلة 2 ما زالت غير مكتملة لأن ليس كل معايير الانتهاء محققة؛ واجهات الكتالوج العامة أُضيفت مبكرًا ضمن عمل المرحلة 5 ولا تُحسب إنجازًا للمرحلة 2.
**آخر تحديث:** 4 ديسمبر 2026

**تحقق Migrations:** في 4 ديسمبر 2026 طُبقت السلسلة الكاملة للـ10 migrations بنجاح ضمن `phase2-final` على قاعدة LocalDB مؤقتة وفريدة `Kemra_Phase1_Codex_20261204`؛ نجحت اختبارات API/Identity/الوسائط، ثم حُذفت قاعدة الاختبار والـLocalDB instance. كما قرأ فحص SQL سجل `KemraDev` دون كتابة وتأكد من وجود الـ10 migrations حتى `20261203131857_AddCategoryCollectionMedia`؛ لم يحتج تطبيق migrations إضافية. التحقق التاريخي السابق للسلسلة ذات الـ7 migrations على `KemraMigrationCheck_20261126` ظل منفصلًا. فحوص SQL التشغيلية للطلبات/المخزون/الخصومات على `KemraDev` لم تُنفذ بعد.

هذا الملف هو المرجع الأساسي لتنفيذ الباك إند الخاص بمتجر Kemra، ولأي أداة برمجية تعمل على المشروع مثل OpenCode. يشرح النطاق والمراحل والقرارات الحالية. لا تعتبر أي ميزة موصولة فعليًا قبل تنفيذها واختبارها على الباك إند.

## 1. التقنية المعتمدة

- **Backend:** C# وASP.NET Core Web API.
- **Database:** Microsoft SQL Server.
- **Data access وmigrations:** Entity Framework Core.
- **Frontend الحالي:** React وVite، ويتصل بالباك إند عبر HTTP API.
- **الصور والفيديو:** تخزين ملفات/كائنات منفصل عن SQL Server؛ قاعدة البيانات تحفظ بيانات الملف ومفتاحه أو رابطه فقط. مزود التخزين لم يُحدد بعد.

لا تستبدل هذا الاختيار بـNode.js أو PostgreSQL أو Supabase دون قرار صريح من صاحب المشروع. يوجد API عام للكتالوج، وواجهات إدارية موصولة للمنتجات البسيطة والتصنيفات والكوليكشنات والوسائط. نموذج الطلبات والمخزون والخصومات موجود، وأُضيفت الآن endpoints تشغيلية للcheckout وإدارة الطلبات والمخزون والخصومات. لم يُثبت تشغيل التغييرات على قاعدة حية أو تطبيق migrations غير المؤكدة. مخزون الـVariants موصول عبر endpoints الإدارة؛ إدارة البنرات وإعدادات المتجر ما زالت محلية تجريبية. لا يُستدل من وجود migrations على تطبيقها على `KemraDev`.

## 1.1 مرجع تصميم البيانات

التصميم المقترح لجداول SQL Server وعلاقاتها وحجز المخزون موجود في [BACKEND_DATA_MODEL.md](BACKEND_DATA_MODEL.md). هذا مرجع التصميم؛ نُفّذت منه شرائح الكتالوج ومخطط المخزون ومخطط الطلبات وIdentity والبنرات وStoreSettings في نموذج EF Core ومigrations مصدرية، ولم تُنفّذ بقية الجداول. يجب مراجعة التصميم قبل إنشاء جداول إضافية.

## 2. مبادئ التنفيذ

1. تنفيذ مرحلة واحدة في كل مرة، مع مراجعة الكود الحالي قبل تعديل الملفات.
2. الحفاظ على واجهات React الحالية، واستبدال مصدر البيانات تدريجيًا بدل إعادة بناء الموقع.
3. عدم وضع أسرار SQL Server أو مفاتيح خاصة في كود المتصفح أو مستودع Git.
4. الخادم هو مصدر الحقيقة للأسعار والخصومات والمخزون وحالات الطلب، وليس المتصفح.
5. لا تُحذف بيانات المعاينة قبل جردها ومقارنة ما يلزم نقله والتحقق من النسخة الجديدة.
6. بعد كل مرحلة: اختبارات مناسبة، مراجعة التغييرات، ثم تجربة الواجهة أو الـAPI قبل الانتقال.
7. Shopify مرجع لسلوك لوحة المتجر حيث ينطبق، وليس مبررًا لإضافة ميزات غير مطلوبة أو غير مناسبة لـKemra. تبقى `docs/ADMIN_SHOPIFY_ROADMAP.md` مرجع لوحة الأدمن الأمامي.

## 3. نطاق متجر Kemra

### المنتجات والتصنيفات

- التصنيفات الأساسية الحالية: العطور، الكوتشات، والساعات.
- تصنيفات قريبة مستقبلًا: الميكاب والإكسسوارات، مع إمكانية إضافة تصنيفات أخرى من الأدمن.
- التصنيف يحدد نوع المنتج الأساسي. الكوليكشن يجمع منتجات لأغراض عرض أو حملة، ويمكن للمنتج الانضمام لأكثر من كوليكشن.
- يختار الأدمن إظهار التصنيف أو إخفاءه/اعتباره قريبًا من الإطلاق.
- لا تُثبّت فئات المنتجات أو خياراتها داخل الكود بطريقة تمنع إضافة نوع جديد من الأدمن.

### خيارات المنتج والمخزون

- المنتج قد يُباع كقطعة واحدة بلا خيارات، أو بخيارات قابلة للبيع مثل حجم العطر، مقاس/لون الكوتشي، لون/موديل الساعة، أو درجة لون الميكاب.
- لكل خيار/Variant قابل للبيع يمكن أن يكون SKU وسعر ومخزون مستقل. لا تُنشأ خيارات وهمية لمنتج لا يحتاجها.
- يفضل فصل الكمية الفعلية عن المحجوزة والمتاحة للبيع، مع سجل دائم لحركات المخزون.

### بنرات الهوم

- البانر يدعم صورة أو فيديو ونصًا وزرًا ووجهة.
- يختار الأدمن وجهة الزر من التصنيفات/الكوليكشنات الموجودة بدل كتابة روابط داخلية عشوائيًا.
- إضافة تصنيف جديد لا تُنشئ بانر تلقائيًا؛ يضيف الأدمن بانرًا ومحتواه ويختار وجهته.

## 4. مراحل التنفيذ

### المرحلة 0 — تثبيت القرارات والنطاق

- مراجعة نموذج بيانات الواجهة ولوحة الأدمن، ومفاتيح `localStorage` وبيانات `IndexedDB` التجريبية.
- تحديد ما يُنقل وما سيُستبدل، دون حذف أو تعديل بيانات قبل اعتماد خطة النقل.
- تحديد بنية المستودع: مشروع Backend مستقل عن ملفات React، مع اختيار مكانه وطريقة تشغيله محليًا.
- تسجيل القرارات المفتوحة: الاستضافة والمنطقة، العملة، مزود تخزين الصور، الدفع، الشحن، الإشعارات وسياسة إلغاء الطلب.

**معيار الانتهاء:** مخطط نطاق وعقود أولية متفق عليها، ولا أسرار أو خدمات خارجية مطلوبة بعد.

### المرحلة 1 — تأسيس ASP.NET Core API

- إعداد مشروع Web API منظم ومسارات API واضحة وقابلة للإصدار مثل `/api/v1`.
- إعدادات مختلفة للتطوير والاختبار والإنتاج، وإدارة الأسرار خارج Git.
- إعداد التحقق من المدخلات، شكل موحد للأخطاء، logging، health checks، وتوثيق API.
- ضبط CORS على نطاقات الواجهة الفعلية وعدم فتحه للجميع في الإنتاج.

**معيار الانتهاء:** تشغيل محلي موثق، endpoints تجريبية سليمة، وفحوص صحة وإعدادات آمنة.

### المرحلة 2 — مخطط SQL Server وEF Core

**الحالة الحالية:** نُفّذت شريحة الكتالوج: `Audiences`, `Categories`, `Collections`, `Products`, `ProductCollections`, `ProductImages`, `ProductOptionGroups`, `ProductOptionValues`, `Variants`, `VariantOptionValues`, `MediaAssets` — أي 11 جدولًا — في `backend/Kemra.Api/Data/KemraDbContext.cs` و`backend/Kemra.Api/Data/Migrations/20261125170935_InitialCatalog.cs`. ونُفّذت شريحة مخطط المخزون: `Inventory` و`InventoryMovements` — جدولان — في النموذج نفسه و`backend/Kemra.Api/Data/Migrations/20261126085452_AddInventory.cs`. ونُفّذت شريحة مخطط الطلبات: `Orders`, `OrderCustomerSnapshots`, `OrderItems`, `OrderEvents` — 4 جداول — في النموذج نفسه و`backend/Kemra.Api/Data/Migrations/20261126091354_AddOrders.cs`. ونُفّذت شريحة مخطط Identity لحسابات الأدمن: `AspNetUsers`, `AspNetRoles`, `AspNetUserRoles`, `AspNetUserClaims`, `AspNetRoleClaims`, `AspNetUserLogins`, `AspNetUserTokens` — 7 جداول — في النموذج نفسه و`backend/Kemra.Api/Data/Migrations/20261126094417_AddAdminIdentity.cs`. ونُفّذت شريحة `Banners` (جدول واحد) في النموذج نفسه و`backend/Kemra.Api/Data/Migrations/20261126100543_AddBanners.cs`. ونُفّذت شريحة `StoreSettings` (جدول واحد) في النموذج نفسه و`backend/Kemra.Api/Data/Migrations/20261126103037_AddStoreSettings.cs`، أي 27 جدولًا في نموذج EF Core و10 migrations مصدرية إجمالًا؛ السبع الأولى تخص الشرائح الموثقة حتى الخصومات، وثلاث migrations لاحقة تخص تكاملات الكتالوج. أضافت migration Identity عمودَي `OrderId?` و`UserId?` إلى `InventoryMovements` مع FK إلى `Orders` و`AspNetUsers` و`DeleteBehavior.Restrict` وفهارس مناسبة، دون إنشاء حساب أو دور أو أي بيانات. تضيف شريحة `Banners` جدولًا واحدًا بوسيط أساسي مطلوب وposter اختياري، ووجهة واحدة بالضبط إلى تصنيف أو كوليكشن عبر CHECK، وأربعة FKs بـ`Restrict` وخمسة فهارس غير فريدة، مع `IsVisible` افتراضه `false`؛ لا رفع وسائط ولا endpoints ولا ربط بالواجهة. وتضيف شريحة `StoreSettings` صفًا واحدًا بـ`Id = 1` ثابت و`ValueGeneratedNever()` وCHECK يمنع بقية المعرفات، مع افتراض `EGP` بلا قيد يحصر العملات، وحد مخزون عام بين 1 و999 افتراضه 4، وبريد مطلوب ووصف فوتر وأربعة روابط تواصل اختيارية، بلا FKs أو فهارس إضافية أو بيانات seed. ونُفّذت شريحة `Discounts` (جدول واحد) في النموذج نفسه و`backend/Kemra.Api/Data/Migrations/20261126105638_AddDiscounts.cs`: كود فريد بطول 3–20 يطبَّق مرة واحدة على إجمالي الطلب قبل الشحن والضرائب، ونوع `percentage` أو `fixed` بسقف 100 للنسبة، وقيمة موجبة وحد أدنى افتراضه 0، وتاريخان تقويميان اختياريان بيوم نهاية شامل، و`IsActive` افتراضه `true`، مع ستة قيود CHECK وفهرس فريد. والـmigration تضيف أيضًا `Orders.DiscountCodeSnapshot?` بطول 20 بلا FK، ويحذف `Down` العمود ثم الجدول، بلا تعديل migrations سابقة. وجود هذه الـmigrations المصدرية لا يثبت تطبيقها على `KemraDev`؛ التحقق من التطبيق والرجوع تم على قاعدة مؤقتة واحدة ثم حُذفت. هذه الشرائح كانت مخططًا فقط وقت كتابة الفقرة. أُضيفت لاحقًا endpoints تشغيلية لإنشاء الطلبات والحجز وتعديل المخزون والتحقق من الخصومات؛ يلزم فحصها على SQL بعد تجهيز قاعدة منفصلة وتطبيق migrations المعتمدة. لا دفع إلكتروني ولا شحن أو إشعارات. واجهات الكتالوج العامة (`GET /api/v1/catalog/categories` و`GET /api/v1/catalog/products` و`GET /api/v1/catalog/products/{id}`) أُضيفت مبكرًا ضمن عمل المرحلة 5، ولا تُحسب إنجازًا لهذه المرحلة.

- تصميم الجداول والعلاقات والقيود والفهارس الأولية، وتنفيذ المخطط عبر EF Core migrations.
- كيانات متوقعة: `Products`, `Categories`, `Collections`, `ProductCollections`, `ProductImages`, `Variants`, `MediaAssets`، مع `Audiences` و`ProductOptionGroups` و`ProductOptionValues` و`VariantOptionValues` من مرجع تصميم البيانات؛ وهذه هي شريحة الكتالوج المنفذة. نُفّذت أيضًا شريحة `Inventory` و`InventoryMovements` وشريحة `Orders` و`OrderCustomerSnapshots` و`OrderItems` و`OrderEvents` وشريحة `Banners` وشريحة `StoreSettings` وشريحة `Discounts`. لا جدول ناقصًا من المرحلة 2. نُفّذت جداول ASP.NET Identity السبعة ضمن هذه المرحلة.
- قرار مؤكد: لا يُنشأ جدول `Customers` في هذه المرحلة؛ الشراء الحالي كضيف، وتُحفظ بيانات العميل ضمن لقطة الطلب `OrderCustomerSnapshots` المرتبطة بـ`Orders`.
- نُفّذت جداول ASP.NET Identity السبعة بمخطط `Version1` الافتراضي ومفتاح `int` وأسماء `AspNet*`، دون `AspNetUserPasskeys`؛ أما تسجيل الدخول والصلاحيات وحماية endpoints الإدارية فتبقى في المرحلة 3.
- استخدام أنواع دقيقة للأموال، وقيود لمنع الكميات السالبة وتكرار SKU عند انطباقه؛ نُفّذت الأموال وتفرد SKU/Barcode في شريحة الكتالوج، ونُفّذت قيود `OnHand >= 0` و`Reserved >= 0` و`Reserved <= OnHand` في `Inventory`. في شريحة الطلبات نُفّذت المبالغ `decimal(18,2)` مع قيود عدم السلبية، وقيود الحالات الثلاث، و`Quantity > 0`، والفهارس الفريدة `IX_Orders_OrderNumber` و`IX_Orders_IdempotencyKey`.
- حفظ نسخة من بيانات المنتج والسعر والاختيار داخل بند الطلب وقت الشراء حتى لا تتغير الطلبات القديمة عند تعديل الكتالوج؛ نُفّذت حقول اللقطة المستقلة في `OrderItems` مع FK مركّب `(ProductId, VariantId) → Variants(ProductId, Id)` وكل الـFKs بـ`Restrict`. قيم اللقطة نفسها تُملأ لاحقًا في خدمة الطلبات.
- شريحة الطلبات: `CurrencyCode` بطول 3 والقيمة الافتراضية `EGP` يحددها التطبيق، و`RequestHash` بطول 64 لـHMAC-SHA-256 بصيغة hex بلا أسرار أو كود حساب بعد، وقواعد انتقال الحالات وتسجيل `OrderEvents` في التطبيق لاحقًا. لا يوجد عمود طريقة دفع بعد.
- شريحة الإعدادات: `StoreSettings.DefaultCurrencyCode` بافتراض `EGP` عند الإطلاق وقابل للتغيير لاحقًا، بلا CHECK يحصر العملات، وواجهة اختيار العملة مؤجلة. حد المخزون المنخفض إعداد عام في `StoreSettings`، يُستخدم مستقبلًا مع `Available = OnHand - Reserved` ولا يُخزَّن في صفوف `Inventory`.
- عدم تخزين ملفات الصور نفسها كـBase64 داخل SQL Server؛ نُفّذ في `MediaAssets` و`Banners` بلا أي عمود `byte[]`.
- شريحة `Banners`: قيود `CK_Banners_Position` و`CK_Banners_Destination_ExactlyOne` و`CK_Banners_Poster_NotPrimary`، وأربعة FKs بـ`Restrict`، وخمسة فهارس غير فريدة؛ التحقق من نوع الـposter وتوافقه مع الوسيط الأساسي مؤجل لخدمة الأدمن لأن CHECK عاديًا لا يقرأ `MediaAssets.Kind`.
- شريحة `StoreSettings`: قيدا `CK_StoreSettings_Singleton` (`[Id] = 1`) و`CK_StoreSettings_LowStockThreshold` (`[LowStockThreshold] BETWEEN 1 AND 999`)، ومفتاح `Id` بـ`ValueGeneratedNever()`، وبلا FKs أو فهارس عدا الـPK أو بيانات seed. القيم الافتراضية الحالية للواجهة موثقة في `BACKEND_DATA_MODEL.md` دون زرعها في قاعدة البيانات.
- شريحة `Discounts`: حُسم أن الكود يُطبَّق مرة واحدة على `Subtotal` قبل الشحن والضرائب، و`Orders.DiscountAmount` هو المبلغ المطبَّق بينما `OrderItems.DiscountAmountSnapshot` يبقى لخصم البنود المؤجل. `Orders.DiscountCodeSnapshot?` بطول 20 بلا FK أو فهرس لأن `RequestHash` لا يكشف الكود. ستة قيود CHECK وفهرس `IX_Discounts_Code` الفريد، وتواريخ `date` بيوم نهاية شامل وفق تاريخ المتجر في مصر، و`IsActive` افتراضه `true`. الخصم الثابت لا يتجاوز `Subtotal`، والتقريب النهائي مرة واحدة بـ`MidpointRounding.AwayFromZero` مسؤولية خدمة الطلبات. المبالغ بعملة المتجر الحالية، وتغيير `StoreSettings.DefaultCurrencyCode` يستلزم مراجعة أو إيقاف الأكواد النشطة. لا نطاقات منتجات/كوليكشن ولا حدود استخدام ولا أنواع متقدمة ولا seed.

**الحالة المتبقية:** شرائح الكتالوج والمخزون ومخطط الطلبات وIdentity والبنرات وStoreSettings وDiscounts موجودة في الكود، وسجل `KemraDev` يؤكد تطبيق الـ10 migrations. وفحوص المخزون والطلبات وIdentity والبنرات والإعدادات والخصومات تغطي أنواعها وعلاقاتها وقيودها وفهارسها؛ وتغطي فحوص الكتالوج بيانات نموذج EF Core لكل قيوده الـ16 وفهارسه الـ22 ومفاتيحه الأجنبية الـ12، بوصفها فحوص نموذج لا تثبت وحدها سلوك SQL. نجحت `phase2-final` على قاعدة مؤقتة، كما نجحت smoke suite الكاملة. مسارات الطلبات والمخزون والخصومات بُنيت وشُغلت، وتأكدت حمايتها من الطلبات غير المصرح بها؛ اختبارات الكتابة الفعلية لهذه المسارات على قاعدة منفصلة ما زالت مطلوبة. الإشعارات والدفع الإلكتروني والشحن ما زالت مؤجلة. لا تُعتبر المرحلة 2 مكتملة.

**معيار الانتهاء:** migrations قابلة للتطبيق والرجوع حسب سياسة المشروع، والقيود والعلاقات مغطاة باختبارات، وكل الجداول المتوقعة أعلاه موجودة؛ ولا تُحسب واجهات المرحلة 5 ضمن هذا المعيار.

### المرحلة 3 — دخول الأدمن وصلاحياته

- حساب أدمن خاص؛ لا يوجد تسجيل عام لحسابات الأدمن.
- البدء بحساب المالك، مع دعم أدوار مستقبلية مثل Admin وEditor عند الحاجة.
- استخدام ASP.NET Core Identity لإدارة الحسابات وكلمات المرور والأدوار، وعدم تخزين كلمات المرور كنص واضح؛ جداوله جاهزة في المخطط، وسُجّلت خدمات Identity ومخازن EF Core و`SignInManager` في الخطوة 1b.
- حماية كل endpoint إداري على الخادم، وليس بإخفاء عناصر الواجهة فقط.
- حماية محاولات الدخول المتكررة نُفّذت بقفل Identity (5 محاولات/5 دقائق) وrate limit ثابت لكل IP على مسار الدخول (5 طلبات/دقيقة، ورد `429`)؛ استعادة الحساب والتحقق بخطوتين مؤجلان.
- مخطط Cookie مُهيَّأ حاليًا في الكود (`HttpOnly` و`SameSite=Lax` و`SecurePolicy=SameAsRequest` في `Development` لأن الخادم المحلي يعمل على `http://localhost:5080`، و`SecurePolicy=Always` في غير `Development` لأن الإنتاج يجب أن يكون خلف HTTPS، ومدة جلسة 8 ساعات مع تمديد منزلق، وحد أدنى 12 حرفًا لكلمة مرور الأدمن)، ويُستخدم الآن في الدخول والخروج الفعليين مع CSRF عبر `X-CSRF-TOKEN` وكوكي `.Kemra.Antiforgery`؛ CORS يسمح بالـcredentials فقط مع origins القائمة في `Cors:AllowedOrigins` بلا wildcard. فحوص smoke الأساسية تعمل على `https://127.0.0.1` بشهادة تطوير محلية ورد تحقق شهادة خاص بالاختبار فقط، دون تغيير مخزن ثقة الجهاز، ثم فحص منفصل يعيد `GET .../csrf` على http في `Development` لمنع رجوع خطأ `500`. قرار الاستضافة النهائي بين Cookie وToken ما زال مفتوحًا.
- دخول العملاء منفصل عن الأدمن؛ الشراء كضيف هو السلوك الأولي، وحسابات العملاء قرار لاحق.

**معيار الانتهاء:** اختبار يثبت أن غير المسجل والعميل لا يستطيعان تنفيذ طلبات الأدمن مباشرة على الـAPI؛ فحوص البنية الأساسية وسياسة `AdminOwnerOnly` على الخروج موجودة، لكن المعيار لا يكتمل قبل وجود endpoints إدارية إنتاجية أخرى غير الدخول والخروج.

**حالة الخطوة 1b (مُنفَّذة):** سُجّلت خدمات Identity (`AddIdentityCore<ApplicationUser>()`، `AddRoles<ApplicationRole>()`، `AddEntityFrameworkStores<KemraDbContext>()`، `AddSignInManager()`)، ومخططات المصادقة/Cookie/default على `IdentityConstants.ApplicationScheme` مع `401`/`403` بصيغة Problem Details، وسياسة `AdminOwnerOnly` التي تشترط دور `Owner` فقط، و`UseAuthentication()`/`UseAuthorization()` في خط الأنابيب.

**حالة شريحة دخول الأدمن (مُنفَّذة ومختبرة بلا قاعدة بيانات):** أُضيفت `GET /api/v1/admin/auth/csrf` و`POST /api/v1/admin/auth/login` و`POST /api/v1/admin/auth/logout` و`GET /api/v1/admin/auth/session` في `Endpoints/AuthEndpoints.cs`؛ الأخيرة محمية بـ`AdminOwnerOnly` وترجع `{ "authenticated": true }` فقط بلا بيانات شخصية. الدخول يتحقق من كلمة المرور والقفل ثم الدور، ولا يصدر كوكي الجلسة إلا بعد نجاحهما، ويقبل دور `Owner` فقط ويرد بخطأ عام `401` لأي فشل. لا يُعاد CSRF في ردَّي الدخول أو الخروج؛ على العميل طلب `GET .../csrf` من جديد بعد كل تغيير جلسة. الخروج محمي بـ`AdminOwnerOnly` وCSRF. فحوص HTTP تثبت رفض غياب/خطأ CSRF، وسماح الأصل المصرح به بالـcredentials دون غيره، وحدّ المحاولات `429`، ورفض الخروج لغير Owner، وغياب مسارات تسجيل عام. **مؤجل:** اختبار تسجيل دخول حقيقي بكلمة مرور مقابل مخزن Identity على قاعدة منفصلة، واستعادة كلمة المرور، و2FA، وendpoints إدارية أخرى.

**حالة الخطوة A (إصلاحات أمان صغيرة، مُنفَّذة، مع إصلاح كوكي Development):** ظهر خطأ `500` محليًا لأن `SecurePolicy=Always` يمنع إصدار antiforgery token على طلب غير SSL في `http://localhost:5080`؛ لذلك عاد كوكي الـantiforgery وكوكي الدخول إلى `SameAsRequest` في `Development` وبقي `Always` في غيرها. بقية الخطوة A لم تتغير: `Password.RequiredLength = 12` مع مزامنة فحص إنشاء المالك في `AdminOwnerProvisioning`، و`ExpireTimeSpan = 8 ساعات` مع `SlidingExpiration`، وتجزئة وهمية عند إيميل غير معروف دون تغيير رسالة `401` العامة. فحوص البنية تثبت `SameAsRequest` في Development و`Always` صراحةً لكل من antiforgery وكوكي الإنتاج، وفحوص smoke الأساسية تعمل على HTTPS محلي، مع فحص منفصل أن `GET .../csrf` على http في Development يرد `200` وليس `500`. تنبيه CodeQL للكوكي الآمن سيبقى مقصودًا على سطر `Development` ويمكن إغلاقه بـ`Dismiss` بالسبب `used in tests/dev only`. `AllowedHosts: "*"` بقي كما هو في `Development` ولا دومين مُخترع؛ وتحديد دومين `Production` بند مفتوح في المرحلة 11. تم تفعيل HTTPS redirection وHSTS (افتراضيات آمنة: بدون preload/بدون includeSubDomains) وForwardedHeaders (X-Forwarded-For/Proto، حد 1، وثوق افتراضي loopback فقط مع إمكانية ضبط KnownProxies/KnownNetworks صراحةً) في غير Development؛ يبقى إعداد TLS/الوكيل العكسي وشبكاته الموثوقة قرارًا خارجيًا يجب ضبطه في البيئة. لم يُختبر تسجيل دخول حقيقي بمخزن Identity.

**حالة الخطوة B (مجموعة الأدمن المحمية وفلتر CSRF موحّد، مُنفَّذة):** أُنشئ `RequireCsrfFilter` للطرق `POST/PUT/PATCH/DELETE` مع نفس خطأ `400` Problem Details، وأُضيفت علامة `RequireCsrfMetadata` عبر `RequireCsrf()` على كل endpoint محمي. مساعد `MapAdminGroup` يطبّق `AdminOwnerOnly` والفلتر مرة واحدة؛ نُقلت إليه `GET/POST /api/v1/admin/catalog/categories` دون تغيير المسارات أو الأكواد. مسارات `auth` بقيت منفصلة، واستُخدم الفلتر على `login` و`logout` فقط دون إضافة جلسة لـ`login`. فحوص `EndpointDataSource` ترفض أي مسار غير auth بلا `AdminOwnerOnly`، وتسمح تحت auth بالمسارات الأربعة المعروفة بالاسم والطريقة فقط (`csrf` GET، `login` POST، `logout` POST، `session` GET)، وترفض أي unsafe endpoint بلا علامة CSRF؛ وتطبيق اختباري صغير يثبت أن الفحوص تفشل فعلًا عند إضافة مسار auth غير معروف وPOST إداري بلا علامة. لم تُلمس قاعدة بيانات أو migrations.

**حالة الخطوة C (المرحلة 4: التصنيفات، إكمال، مُنفَّذة):** أُضيف `PUT /api/v1/admin/catalog/categories/{id}` بجسم كامل بخمسة حقول فقط (`Slug` و`Name` و`Position` و`IsVisible` و`IsComingSoon`) بلا `Id` أو `ParentId` أو ربط كيان EF مباشر؛ البوليان مطلوبان صراحةً، ونُسخت قواعد التحقق من الإنشاء (slug بالنمط وحد 128، name حد 128، position غير سالب). تغيير الظهور والترتيب يتم عبر هذا الـPUT نفسه بلا endpoints إضافية. أُضيف `DELETE /api/v1/admin/catalog/categories/{id}` للفحص فقط: يسمح بالحذف إذا لم يكن التصنيف مستخدمًا، ويرجع `409` عامة إذا وُجدت منتجات أو بنرات أو روابط product-collection عبر المنتجات أو تصنيفات فرعية (بسبب FK من نوع `Restrict`)، و`404` للغائب، و`204` عند الحذف الناجح. تكرار الـslug في PUT يرجع `409` عبر نفس آلية `SqlException` 2601/2627 بلا تفاصيل SQL، وأي فشل حفظ آخر يرجع `503` عامة. المساران داخل `MapAdminGroup`، لذا يمران بحارس `AdminOwnerOnly` وعلامة CSRF تلقائيًا. الفحوص تغطي DTO والتحقق و401 و403 وغياب/خطأ `X-CSRF-TOKEN` قبل أي استعلام و400 للمدخلات غير الصالحة مع token صحيح؛ وفحوص SQL الحقيقية لـ200/201/204/409/404 تبقى متخطاة ما لم تُضبط `KEMRA_ADMIN_CATALOG_TEST_CONNECTION` على `KemraMigrationCheck_20261126`، ولا يُدعى أنها تحققت. **تزامن تعديل التصنيفات مؤجل:** كيان `Category` لا يحتوي `RowVersion`، ولم يُضف حقل ولا migration ولا `If-Match`؛ آخر حفظ يكسب. هذا مقبول حاليًا لأن مالك أدمن واحد، وإضافة حماية تزامن لاحقًا تتطلب قرارًا صريحًا بإضافة `RowVersion` وmigration. لا يُدعى وجود حماية تزامن في هذه الخطوة.

**حالة الخطوة D (المرحلة 4: الكوليكشنات، مُنفَّذة):** أُضيفت أربعة مسارات داخل `MapAdminGroup` نفسه: `GET` و`POST` على `/api/v1/admin/catalog/collections`، و`PUT` و`DELETE` على `/{id}`. القائمة تعيد كل الكوليكشنات بما فيها المخفية بترتيب `Position` ثم `Id`، دون كيانات EF أو حقول زائدة. الـDTO محدد بلا `Id` ولا ربط كيان مباشر؛ التحقق مطابق للنموذج: slug بنفس نمط التصنيفات وحد 128، name مطلوب وحد 128، position غير سالب، و`NavigationEnabled` و`HomeEnabled` كلاهما `bit` مطلوب؛ في الإنشاء يُطبَّق افتراض النموذج `true` عند غيابهما، وفي التعديل يُلزم ذكرهما صراحةً. الـ`PUT` استبدال كامل. الـ`DELETE` يمنع حذف أي كوليكشن مرتبط بـ`ProductCollection` أو بنر ويرجع `409` عامة، والغائب `404`، والنجاح `204`. تكرار slug عبر `SqlException` 2601/2627 يرجع `409` عامة، وأي فشل حفظ آخر يرجع `503` عامة، بلا تفاصيل SQL في الاستجابة. فحوص الحارس والحقن تغطي المسارات الأربعة، و401 و403 و400 لغياب أو خطأ `X-CSRF-TOKEN` قبل أي استعلام، و400 للمدخلات غير الصالحة؛ وفحوص SQL الحقيقية لـ200/201/204/409/404 تبقى متخطاة ما لم تُضبط `KEMRA_ADMIN_CATALOG_TEST_CONNECTION` على `KemraMigrationCheck_20261126`، ولا يُدعى أنها تحققت. **تزامن الكوليكشنات مؤجل كذلك:** لا يوجد `RowVersion`، ولم يُضف حقل ولا migration ولا `If-Match`؛ آخر حفظ يكسب، وإضافة حماية تزامن لاحقًا تتطلب قرارًا صريحًا. إدارة ربط المنتجات بالكوليكشنات (`ProductCollection`) أُضيفت لاحقًا في الخطوة E الموضحة أدناه. لم تُلمس قاعدة بيانات ولا migrations.
**حالة الخطوة E (المنتجات وربطها بالكوليكشنات):** أُضيفت مسارات إدراج وعرض وتعديل وأرشفة المنتجات، ومسارات `GET` و`PUT /collections/{id}/products` لإدارة ربط ProductCollection؛ الواجهة تستعمل Admin API للمنتجات البسيطة. إدارة بيانات الـVariants الموجودة (SKU والسعر والتكلفة والحالة والمخزون) متاحة؛ إنشاء/حذف مجموعات وتركيبات الخيارات ما زال غير منفذ. فحوص SQL التي تتطلب قاعدة منفصلة لا تعمل ما لم يمر إعدادها عبر بوابة الاتصال الصارمة.
**الحالة الراهنة للمرحلة 4 (تحديث 4 ديسمبر 2026):** أُضيفت مسارات API لتعديل المخزون وحركاته، وإنشاء الطلبات وحجز المخزون مع idempotency وإدارة الحالات، وإنشاء/تحديث الخصومات والتحقق منها؛ كما رُبطت واجهات المتجر والأدمن بهذه المسارات. سجل `KemraDev` محدث، وأُعيد تشغيل الـAPI. اجتاز اختبار تكامل على قاعدة LocalDB مؤقتة: إنشاء خصم والتحقق منه، checkout كاش عند الاستلام، حساب الإجمالي دون الشحن المؤجل، idempotency، حجز المخزون وحركاته، وتسلسل حالات الطلب مع ETags والشحن ثم الدفع بعد التسليم. حُذفت قاعدة الاختبار بعد النجاح؛ لم تُنشأ طلبات أو خصومات على `KemraDev`. إدارة بيانات الـVariants الموجودة متاحة، لكن إنشاء/حذف تركيباتها، والدفع الإلكتروني والشحن والإشعارات مؤجلة. هذا التحديث يحل محل الوصف السابق في الفقرة.

### المرحلة 4 — إدارة التصنيفات والكوليكشنات والمنتجات والوسائط

- CRUD للتصنيفات والكوليكشنات، وتحديد حالة الظهور في الموقع والتنقل.
- CRUD للمنتجات، حالات النشر، SEO، tags، SKU/barcode عند الحاجة، السعر والتكلفة والخيارات.
- إدارة خيارات المنتج بمرونة: حجم، لون، درجة، مقاس أو منتج بلا خيارات.
- تسجيل صور وفيديوهات المنتجات والبنرات في خدمة تخزين ملفات يختارها المالك؛ تخزين مراجع الملفات وبياناتها في SQL.
- رفع آمن من الأدمن، والتحقق من النوع والحجم، وترتيب الصور والنص البديل.
- اختيار وجهة CTA للبانر من تصنيف أو كوليكشن صالح.
- استخدام الأرشفة/إيقاف النشر بدل حذف سجلات مرتبطة بطلبات سابقة.

**معيار الانتهاء:** إضافة منتج وخياراته ووسائطه من الأدمن واسترجاعها من API مع اختبار صلاحيات الرفع.

### المرحلة 5 — API الكتالوج وربط واجهة المتجر

- endpoints عامة للمنتجات، تفاصيل المنتج، التصنيفات، الكوليكشنات، البحث والفلاتر والترقيم.
- طبقة خدمة واحدة في React تستبدل مصدر DummyJSON تدريجيًا.
- توصيل الهوم والسلايدرات وصفحات التصنيف والبحث وتفاصيل المنتج بنفس نموذج البيانات.
- دعم حالات التحميل والفراغ والأخطاء وإعادة المحاولة.
- الحفاظ على مسارات وروابط الموقع الحالية قدر الإمكان.

**معيار الانتهاء:** الواجهة تعرض المنتجات المنشورة من SQL Server، وتغييرات الأدمن تظهر دون تعديل يدوي في الواجهة.

### المرحلة 6 — المخزون والحجز والتزامن

- إضافة المنتج للسلة لا يحجز المخزون.
- عند قبول الطلب، يحجز الخادم الكميات المطلوبة داخل معاملة SQL ذرية، بشرط توافرها.
- إذا تنافس عميلان على آخر قطعة، ينجح حجز واحد فقط؛ لا نعتمد على ترتيب أزرار المتصفح أو قراءة مخزون قديمة.
- الطلب الملغى يحرر الكمية المحجوزة. عند الشحن يتحول الحجز إلى خصم فعلي وفق نموذج المخزون المعتمد.
- تسجيل كل تعديل أو حجز/تحرير مع السبب والوقت والطلب/المستخدم.
- استخدام مفتاح idempotency لمنع إنشاء طلب مكرر عند إعادة إرسال نفس الطلب أو الضغط مرتين.
- وضع سياسة واضحة للطلبات غير المؤكدة أو التي لم تُجهز؛ لا يتم تحرير حجز COD تلقائيًا بمهلة قبل اعتماد سياسة التشغيل.

**معيار الانتهاء:** اختبار تزامن يرسل طلبين على آخر قطعة ويثبت نجاح واحد فقط، مع عدم وجود مخزون سالب أو طلبات مكررة.

### المرحلة 7 — Checkout والطلبات

- استقبال الطلب كضيف والتحقق من بيانات الاتصال والعنوان.
- إعادة حساب الأسعار والخصومات والمجموع على الخادم؛ تجاهل الإجمالي المرسل من المتصفح.
- التحقق من حالة النشر والـVariant والكمية والمخزون قبل قبول الطلب.
- إنشاء الطلب وبنوده وحجز المخزون ضمن معاملة واحدة.
- دعم COD مبدئيًا إذا اعتمده المالك؛ لا يُسجل الطلب Paid لمجرد إرساله.
- فصل حالة الدفع عن حالة التجهيز/الشحن.
- تسجيل أحداث انتقال الحالة في `OrderEvents` لتكوين سجل زمني موثوق.

**معيار الانتهاء:** طلب تجريبي يظهر مرة واحدة في SQL والأدمن، بمجموع صحيح، وحجز مخزون وسجل حالات صحيح.

### المرحلة 8 — توصيل لوحة الأدمن

- استبدال التخزين المحلي للمنتجات والمخزون والطلبات والبنرات والكوليكشنات والخصومات والإعدادات باستدعاءات API.
- إكمال البحث والفلاتر والتعديل الفردي/الجماعي وفق الموجود في واجهة الأدمن ومرجع Shopify.
- سجل زمني للطلب، وسجل تعديلات المخزون، ورسائل نجاح/خطأ حقيقية من الخادم.
- إبقاء أي وظيفة غير موصولة معلّمة بوضوح كمعاينة؛ لا توصف البيانات المحلية بأنها مزامنة حقيقية.

**معيار الانتهاء:** عمليات الأدمن المختارة تحفظ في SQL وتبقى بعد تسجيل الخروج أو فتح الموقع من جهاز آخر.

### المرحلة 9 — الخصومات ومحتوى المتجر وإعداداته

- التحقق من الخصم على الخادم: الصلاحية، فترة العمل، الحد الأدنى، وطريقة الحساب. مخطط `Discounts` جاهز من المرحلة 2، لكن التطبيق الفعلي للكود والتقريب النهائي يبقى في هذه المرحلة؛ يُحسب الخصم مرة واحدة على `Subtotal` قبل الشحن والضرائب، مع يوم نهاية شامل وفق تاريخ المتجر في مصر وتقريب `MidpointRounding.AwayFromZero`.
- إدارة البنرات والتصنيفات والكوليكشنات وإعدادات المتجر من الأدمن.
- تظل قواعد الأسعار والإجماليات والخصومات محسوبة على الخادم.
- حدود الاستخدام أو قواعد خصم متقدمة تُضاف فقط بعد تحديد احتياج العمل.

**معيار الانتهاء:** ما يظهر للعميل يتطابق مع إعدادات الأدمن، والخصم غير الصالح لا يمكن تمريره بتعديل طلب الواجهة.

### المرحلة 10 — الإشعارات والدفع والشحن

- اختيار مزود البريد/SMS/WhatsApp الذي يملكه المالك، ثم إرسال إشعار عند وصول طلب أو تغير حالته.
- تنفيذ الإشعارات كأعمال خلفية بحيث لا يضيع الطلب إذا تعطل مزود الرسائل.
- إضافة بوابة دفع لاحقًا مع التحقق من webhooks على الخادم، وعدم الثقة في صفحة العودة بالمتصفح.
- إضافة أسعار ومناطق الشحن أو تكامل شركة الشحن بعد اعتماد السياسة.
- الطلب والدفع والشحن عمليات منفصلة في السجل والحالات.

**معيار الانتهاء:** كل تكامل يختبر في بيئة اختبار للمزود قبل تفعيله للعملاء.

### المرحلة 11 — الأداء والأمان والاستضافة والإطلاق

- اختيار استضافة API وSQL Server والمنطقة والدومين وبيئة staging/production.
- تقديم الصور والملفات عبر CDN/خدمة ملفات مناسبة، وفهرسة استعلامات الكتالوج والبحث.
- تخزين مؤقت لبيانات القراءة العامة عند الحاجة فقط؛ لا تستخدم cache قديمًا لاتخاذ قرار بيع آخر قطعة.
- ضبط حدود الاتصالات والطلبات، ومراقبة أخطاء API وSQL وزمن الاستجابة.
- اختبار ضغط منفصل لتصفح الموقع وآخر لعمليات الشراء المتزامنة، ثم اختبار مختلط يحاكي استخدامًا قريبًا من الواقع.
- تحديد هدف اختبار (عدد المستخدمين المتزامنين ومعدل الطلبات وزمن الاستجابة المقبول) بعد اختيار الاستضافة؛ لا يوجد ضمان رقم محدد قبل القياس.
- نسخ احتياطي دوري وتجربة استعادة، HTTPS، مراجعة الصلاحيات والأسرار، وخطة نشر وترحيل migrations.
- HTTPS redirection وHSTS مفعّلان في غير Development؛ يبقى إثبات حسم الاستضافة وإنهاء TLS والشهادات وdomain مطلوبًا خارجيًا.
- تأكيد HTTPS في الإنتاج: سياسة `Cookie.SecurePolicy = Always` تمنع إصدار الكوكي ورمز CSRF على طلب http؛ يجب التحقق أن مسارات الأدمن و`GET /api/v1/admin/auth/csrf` تعمل خلف HTTPS فعلي قبل النشر.
- ضبط ForwardedHeaders (`X-Forwarded-For`/`X-Forwarded-Proto`) بشكل صحيح خلف أي reverse proxy؛ حد الدخول الحالي 5 محاولات/دقيقة محسوب على `RemoteIpAddress`، فبدون هذا الضبط يُحتسب الزوار خلف proxy كعنوان IP واحد.
- `AllowedHosts` في `Development` هو `*` من appsettings الأساس؛ `Production` يتطلب hosts صريحة غير `*` ولا يُخترع دومين في هذه المرحلة.

**معيار الانتهاء:** تقرير اختبار على استضافة محددة، ونسخة احتياطية مجرّبة، وخطوات نشر واستعادة موثقة.

## 5. قرارات ما زالت مفتوحة

هذه القرارات لا تمنع تصميم المراحل الأولى، لكنها مطلوبة قبل مراحلها المعنية:

- مزود الاستضافة وموقع الخوادم، وهل API وSQL يعيشان عند نفس المزود.
- دومين الإنتاج المسموح لـ`AllowedHosts`؛ يبقى `*` في Development، ويُحدد الدومين الفعلي مع قرار الاستضافة في المرحلة 11.
- العملة والأسعار التي ستُعرض للعميل: `EGP` افتراض الإطلاق في `StoreSettings` وقابلة للتغيير لاحقًا، بلا قيد يحصر العملات؛ واجهة اختيار العملة مؤجلة إلى مرحلة ربط الإعدادات بالواجهة.
- مزود تخزين الصور والفيديو وCDN.
- طريقة الدفع عند الإطلاق، ثم مزود الدفع الإلكتروني إن أُضيف.
- مناطق الشحن ورسومه ومزود الشحن.
- قناة إشعارات المالك والعملاء.
- سياسة تأكيد/إلغاء طلبات COD، ومتى يحرر المخزون للطلبات غير المؤكدة.
- حقول بيانات الضيف وسياسة الاحتفاظ ببياناته.
- هدف اختبار الضغط الواقعي، مع التمييز بين زوار متزامنين وطلبات في الثانية.

## 6. قواعد مراجعة OpenCode

عند تنفيذ أي مرحلة، يجب على OpenCode:

1. قراءة هذا الملف و`docs/ADMIN_SHOPIFY_ROADMAP.md` وملفات المشروع ذات الصلة قبل التعديل.
2. الإبلاغ عن الملفات التي سيغيرها وخطة التغيير قبل التنفيذ.
3. الالتزام بـC# وASP.NET Core وSQL Server وEF Core؛ عدم إدخال منصة أو قاعدة بديلة من تلقاء نفسه.
4. عدم إنشاء أسرار أو الاتصال بخدمات حقيقية أو تنفيذ نشر من غير طلب صريح.
5. بعد التنفيذ، عرض الملفات والتغييرات، وتشغيل الاختبارات والبناء المناسبين، وذكر النتيجة الفعلية لا المتوقعة.
6. عدم الانتقال للمرحلة التالية قبل مراجعة صاحب المشروع والمرحلة الحالية.



---

## Unified Engineering Hardening Batch (implemented; verification status distinguished)

**Scope**: KEMRA backend only; not a claim that KEMRA is a complete e-commerce system or production-live. No DB was accessed in this batch; no migration was applied.

### Implemented and covered by non-SQL checks where noted
- **TEST-001/002 test isolation**: CatalogEndpointChecks is no longer in default; it is explicit admin-catalog-public-sql, read-only, uses SqlTestConnectionGate, never ConnectionStrings__Kemra. Default non-SQL cannot activate SQL. WithAppAsync clears inherited ConnectionStrings__Kemra and KEMRA_ADMIN_CATALOG_TEST_CONNECTION per app and restores process env; no-op production test connection is test-only, no real DB. Explicit SQL app args come only from accepted gate. admin-sql-gate-policy remains.
- **SEC-001 admin sessions**: per-request AdminOwnerSessionValidator rechecks user exists, Identity lockout/disabled state, current Owner, security-stamp match; rejects + signs out on failure/store error. No public auth change; no JWT; cookie/CSRF preserved. No custom disabled flag exists. Non-SQL admin-owner-session covers valid/revoked/locked/stamp/anonymous/non-Owner/missing. Real DB role/security-stamp changes still need SQL runtime verification. Security stamps are not manually trusted.
- **SEC-002**: no-store on /api/v1/admin/auth/* success+errors (CSRF/login/logout/session), plus existing admin-catalog no-store. Public catalog unaffected. Tested in admin-catalog-http-contract.
- **DATA-001**: Category + Collection DELETE use Serializable, recheck references inside transaction, commit; DbUpdateConcurrencyException -> 409; SQL FK 547 -> existing in-use 409; unknown DB -> 503. Product DELETE unchanged. Real SQL race verification deferred.
- **DATA-004**: CK_Products_PublicationStatus allows only draft,published,archived; admin validation retained. Pending migration 20261201160000_AddCategoryAndProductIntegrityChecks, not applied; existing data not checked.
- **DATA-005 (محدّث):** دعم `ParentId` وإدارة التصنيفات الهرمية موجودان الآن في DTOs وAdmin API، مع منع الإسناد الذاتي والتحقق من الدورات في API. قيد قاعدة البيانات يمنع الإسناد الذاتي؛ منع الدورات الأطول يعتمد على تحقق API.
- **OPS-001**: production AllowedHosts explicit non-wildcard required; no domain invented. Production config has no value -> startup fails until externally set. appsettings.Production.AllowedHosts is empty; Development wildcard. Existing HTTPS/HSTS/forwarded remains. Invalid KnownProxies/KnownNetworks entries throw; no trust-all. External trusted proxies/networks + TLS port + certs remain deployment requirements.
- **OPS-002 Data Protection**: AddDataProtection; optional DataProtection:KeyStoragePath, DataProtection:ApplicationName. No key material in repo. Production persistent shared key storage + access restrictions + key protection/cert/DPAPI + retention/rotation + multi-instance shared storage must be configured/verified. No claim multi-instance readiness.
- **OPS-003**: production requires non-empty ConnectionStrings:Kemra; no silent no-arg UseSqlServer fallback in production; no conn string logged. GET /api/v1/health liveness unchanged; GET /api/v1/health/ready readiness uses IDatabaseReadinessProbe (Database.CanConnectAsync) and safe 503. Non-SQL admin-readiness uses substitute. No readiness DB call in tests. Secure conn injection external. Production conn + readiness not verified against real DB.
- **PERF-001**: no breaking admin list change. Public catalog already CatalogQueries.NormalizePaging (DefaultPageSize=20, MaxPageSize=50) and AsNoTracking/projections. Admin lists remain contract-compatible; recommend explicit admin page/filter contract before caps. No speculative schema/index changes.
- **AUTH-001**: SemaphoreSlim serializes in-process Owner provisioning; Serializable. No run. Cross-process/first-Owner DB uniqueness remains required; no apply in this batch.
- **API-001/002**: POST Location remains collection for compatibility; PATCH application/json + application/merge-patch+json, merge/null semantics + If-Match preserved. No stylistic change.
- **OPS-004**: UseExceptionHandler + AddProblemDetails; no internal details; no secrets logging; production Warning; Development no EnableSensitiveDataLogging, Microsoft.EntityFrameworkCore=Warning.
- **مؤجل/غير منفذ:** الدفع الإلكتروني، الشحن، الإشعارات، مواقع المخزون المتعددة، إنشاء أو حذف تركيبات الـVariants، سجل أحداث غير قابل للتعديل على مستوى قاعدة البيانات، وقيود/Triggers إضافية للإجماليات والحالات. اختُبرت إضافات checkout والطلبات والمخزون والخصومات البرمجية على قاعدة اختبار مؤقتة بعد إعادة تشغيل API المحلي؛ لم يُختبر ضغط الشراء المتزامن أو مزود دفع أو شحن فعلي.

### Pending migration / external verification
Migration 20261201160000_AddCategoryAndProductIntegrityChecks created, not applied, no existing data audit, no DB. Future authorized dotnet ef migrations script, validate CHECK, existing invalid rows, SQL concurrency tests. Separate exact SQL selector required.

Non-SQL test selectors added: admin-owner-session, admin-readiness, admin-catalog-integrity. SQL-only not run: admin-catalog-public-sql (read-only, gated). Existing admin-catalog-phase-1-4c-sql etc unchanged. No SqlTestConnectionGate change.

Total source migrations: 11. The latest documented read of `KemraDev` on December 4, 2026 found the first 10 applied through `20261203131857_AddCategoryCollectionMedia`; `20261204153714_AddCategoryDescription` was not applied at that verification. A fresh direct read is required before changing the database. The historical test databases were temporary and are documented as deleted; no persistent test database is confirmed.

---

## 2026-12-07 Hardening Batch

### Task 1 — Category DELETE shared-context safety (implemented; verification status honest)

- `AdminCatalogEndpoints` Category DELETE performs EF Core checks sequentially + short-circuits on blocking results on the scoped `KemraDbContext`; no `Task.WhenAll`. Existing hierarchy, `reassignProducts`, Serializable transaction and `CategoryInUse()` 409 responses are preserved; `DbUpdateException`/`SqlException` foreign-key violation **SQL 547** returns `CategoryInUse()`, other save/database failures keep their existing responses. No migration.
- `AdminCatalogEndpointChecks` adds non-SQL source checks for no `Task.WhenAll`, SQL 547→`CategoryInUse`, retained FK catch + `ForeignKeyViolationErrorNumber == 547`, and `CategoryInUse` catch precedence. Real SQL checks remain **SKIPPED** unless `KEMRA_ADMIN_CATALOG_TEST_CONNECTION` + explicit `admin-category-sql` are supplied; no `KemraDev` access.

### Task 2 — Security-stamp + current-Owner session invalidation (implemented; no new schema)

- Registers `ISecurityStampValidator`→`SecurityStampValidator<ApplicationUser>` and `SecurityStampValidatorOptions.ValidationInterval = 5 minutes`. Rationale: bound stale-claim exposure while avoiding a database read on every authentication check; Kemra's own per-request `AdminOwnerSessionValidator` still rechecks stamp, user, lockout, claims and current `Owner`, so password changes, logout and revocation invalidate stale cookies immediately when the stamp changes and other checks run every request.
- Cookie `OnValidatePrincipal` runs `SecurityStampValidator.ValidatePrincipalAsync`, then Kemra per-request validation. Existing `OnRedirectToLogin`/`OnRedirectToAccessDenied`, routes, OwnerOnly authorization, CSRF and cookie settings are preserved. Framework stamp checks + Kemra checks are **composed**, rather than discarding the existing stronger validator.
- **Session status clarification:** task requires session rejection **401** when current `Owner` or stamp no longer matches; this takes precedence over any broader older note that authenticated non-Owner receives 403. A separately authenticated principal that reaches an `OwnerOnly` endpoint still receives **403**; session-level invalid principals receive **401**.
- `logout` retains `SignOutAsync`, then `UpdateSecurityStampAsync(currentUser)`; `IdentityResult` failure returns existing **503**, success returns existing **200**. **Documented effect:** logout invalidates captured/replayed cookies on every device; it logs the Owner out of all devices, not only the current browser.
- Structural checks prove registration, `ValidationInterval`, framework + Kemra event hooks, current `Owner`, current stamp, rejection cases and `UpdateSecurityStampAsync`. Logout replay + revocation checks live in `KemraHttpE2EChecks`; disposable SQL verification remains separate. No migration.

### Task 3 — Persistent shared Data Protection keys (implemented; external key custody still a Deployment/Decision item)

- `AddDataProtection`, `SetApplicationName("Kemra")`. `PersistKeysToFileSystem` uses **`DataProtection:KeysDirectory`**; legacy **`DataProtection:KeyStoragePath`** remains accepted. Paths are read only from configuration (environment variables/user secrets/secure deployment configuration); no real path, key material or invented storage location is committed. `DataProtection:ApplicationName` is not required; shared application name is fixed.
- Outside **Development** and **Testing**, startup throws a clear `InvalidOperationException` if no keys directory is configured. Explicitly registered test persistence in `SmokeDataProtectionStartup`, selected by **`KEMRA_SMOKE_DP_KEY_DIRECTORY`**, remains compatible; `SmokeDataProtectionStartup` must not run in real production. Non-SQL checks cover app name, Development/Testing, fail-fast, file persistence, Production keys directory, smoke names, and all pre-existing smoke checks.
- `appsettings.Production.json` has empty `DataProtection:KeysDirectory`, empty legacy `DataProtection:KeyStoragePath`, `ApplicationName=Kemra`; empty values intentionally fail until deployment supplies a directory. **Directory sharing alone does not protect keys:** deployment must restrict permissions, back up/retain/rotate keys, protect keys at rest, and ensure multi-instance/restart persistence on shared storage. Key encryption (OS DPAPI / certificate / cloud key vault) and final **storage provider = Decision**; no provider package added. Framework warns `No XML encryptor configured` when keys are persisted unencrypted; production must address that separately.

### Task 4 — Chained login rate limiting + lockout DoS analysis (implemented; lockout policy = Decision, not changed)

- `POST /api/v1/admin/auth/login` retains **5 requests/minute per remote IP** and adds **30 requests/minute service-wide across all IPs**, both fixed one-minute windows, queue 0, `429`. `PartitionedRateLimiter.CreateChained(perIpLogin, globalLogin)` is installed as `options.GlobalLimiter`, conditionally selecting no-limiter partitions for non-login traffic. The `AdminLogin` endpoint policy remains attached but is a no-op because the chained global limiter owns acquisition; no API route/status changes. Failed, rejected and CSRF-rejected login attempts reaching the login endpoint count. Existing `GuestCheckout` is unchanged.
- `LoginRateLimitingChecks` proves per-IP rejection at attempt 6, global rejection at attempt 31 across distinct IPs, non-login isolation, constants, `CreateChained`, one-minute windows, `429`, event wiring. Existing HTTP check proves 429. No real IP/network service. Correct reverse-proxy `X-Forwarded-For` configuration remains required; per-IP otherwise keys on the proxy address.
- Identity lockout remains unchanged: `AllowedForNewUsers=true`, **5 failed attempts**, **5-minute lockout**, `CheckPasswordSignInAsync(lockoutOnFailure:true)`. **Decision:** anyone knowing the Owner email can cause lockout DoS every five minutes; neither rate limiting nor logout clears it. **Options for project-owner decision (not implemented):**
  1. **2FA / MFA**, preferably TOTP or WebAuthn, with login-stage recovery and separate backoff; reduces password-guessing value but wrong-password lockout may still require lockout policy adjustment.
  2. **Progressive exponential backoff** instead of hard account lockout, with global/per-IP limits + per-account fairness + admin/owner recovery, avoiding a fixed five-minute remote lockout while slowing guessing.
  3. **Per-email rate limiting**, tuned separately from per-IP/global; better fairness across shared IPs but itself lets a third party consume a known account's attempts unless paired with 2FA/progressive delays/recovery, so choose thresholds carefully.

### Task 5 — Production allowed hosts + baseline security headers (implemented; domain remains externally required)

- In **Production**, `ValidateProductionAllowedHosts` rejects null/empty, `*`, wildcards, `?`, `*.` and any `*`/`?` hosts before startup. Message explicitly requires explicit `AllowedHosts`; **no production domain is invented**. `appsettings.json` retains `*` for Development; `appsettings.Production.json` has `"AllowedHosts": ""` placeholder. Production must externally set the actual allowed host. No API route/status changes.
- Middleware on **every response** (including errors/404/401/429) sets `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: no-referrer`. Requests under `/api/v1/admin/*` (case-insensitive) set `Cache-Control: no-store`; existing narrower admin no-store blocks remain. `SecurityHeadersChecks` covers baseline, error/unknown, admin, case, public, wildcard, empty, explicit local test host and repository placeholder.
- **Transport scope:** Task instructions say HTTPS redirection, HSTS and ForwardedHeaders are deferred for Phase 11 and must not be enabled; **current repo state differs:** they are already implemented in non-Development (`UseHttpsRedirection`, `UseHsts`, `UseForwardedHeaders`, safe loopback defaults + optional trusted proxies/networks). This task does **not** newly enable them, does not configure TLS/proxies, and does not remove existing behavior. Phase 11 remains open for external TLS termination, trusted proxy/network, certificate, domain verification, HSTS rollout and real-host checks.

### Task 6 — Bounded public catalog queries + per-IP catalog rate limiting (implemented; no schema changes)

- `GET /api/v1/catalog/products` validates before **any** query: `search` max **100**, `categorySlug` max **128**, `collectionSlug` max **128**, `audienceCode` max **128**. Over-limit values return `Results.ValidationProblem` **400**; null/empty/whitespace values keep existing behavior. Constants live in `CatalogQueries`. Existing paging/content behavior unchanged. Shared `CatalogQueries.PublishedProducts` remains query construction; public endpoint is the validation boundary.
- All public `/api/v1/catalog/*` reads (`categories`, `collections`, `products`, `products/{id}`) require **`CatalogPublic`** rate limiting: **120 requests/minute per remote IP**, fixed window, no queue, **429**. Conditional no-op partitions in Task 4's `GlobalLimiter` remain inert for non-login; per-endpoint `CatalogPublic` acquisition applies only to catalog. `CatalogProtectionChecks` verifies every catalog route, over-limit rejection for all four fields, no-database early rejection, constants, per-IP key wiring, 120 + 429 boundary. Correct reverse-proxy `X-Forwarded-For` remains required; per-IP otherwise keys on proxy address.

## Explicitly out-of-scope / not implemented (scope check)

- **Browser price/discount/total recomputation:** not changed. Browser totals shown in checkout are display; server rechecks prices, discounts, totals and reservations. Real checkout already uses server pricing + inventory reservation; production verification belongs to backend Phase 7/9. No new checkout calculation engine was built.
- **Customer data in `localStorage`:** not added. Checkout customer/order data uses in-memory form/result + server checkout; current browser `localStorage` scan finds no checkout customer persistence. Any remaining local customer preview data is out-of-scope and must be removed when real orders require it; server order snapshots are preferred. Task 8 slims only favorites/cart/order-render records + actual local admin data without claiming customer-data migration.
- **`AdminProductsPage.jsx` refactor:** no such file in current repo; actual `AdminProductsWorkspace.jsx`. No page split, shared image-compression refactor, dialog **focus trap**, or **Escape** handling was added. (Task 9 changed only stable variant keys; Task 8 changed persistence, not dialogs.)
- **Category `RowVersion`:** not added. **Decision:** project owner must choose concurrency protection; implementing it would require explicit approval + migration + `If-Match`; **no migration** was created. Current category last-save-wins behavior remains documented elsewhere.
