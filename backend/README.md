# Kemra Backend

هيكل ASP.NET Core Web API مستقل عن تطبيق React/Vite في جذر المستودع. يحتوي نموذج EF Core على 30 جدول تطبيق/هوية (+ جدول سجل الترحيلات) و15 ملف migration مصدرية في `Kemra.Api/Data/Migrations/`. **حالة تطبيق الـMigrations على `KemraDev`: تم التحقق منها بقراءة مأذونة (2026-12-11) — 15 migration مطبقة**، والحالة الموحدة في [Master Roadmap §2B صف 2a](../docs/KEMRA_MASTER_ERP_ROADMAP.md). يلزم إعادة قراءة سجل القاعدة الحية قبل أي تطبيق جديد وبموافقة صريحة. لا تخلط بيانات اختبار أو ترحيلات غير متحققة مع `KemraDev`.

هذا الملف هو مرجع **تشغيل Backend وبنائه واختباره**. تفاصيل المخطط والقيود في [`docs/BACKEND_DATA_MODEL.md`](../docs/BACKEND_DATA_MODEL.md)، وأدلة التنفيذ وتاريخه في [`docs/BACKEND_ROADMAP.md`](../docs/BACKEND_ROADMAP.md)، والحالة الموحدة الحالية في [Master Roadmap §2B](../docs/KEMRA_MASTER_ERP_ROADMAP.md).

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

المشروع `Kemra.Api.Tests` تطبيق console بدون حزم اختبار خارجية:

- **النطاق الأساسي:** يشغّل نفس خط أنابيب التطبيق على Kestrel بمنفذ ديناميكي، ويتحقق من `/api/v1/health` ومستند OpenAPI، ويفحص نموذج EF Core وبصمة خيارات الـVariant وبيانات وصف مخطط المخزون والطلبات وIdentity والبنرات والإعدادات والخصومات دون فتح اتصال.
- **مجموعات SQL:** لا تعمل إلا بمتغير `KEMRA_ADMIN_CATALOG_TEST_CONNECTION` بعد اجتياز بوابة `SqlTestConnectionGate` (خادم وقاعدة محددان حرفيًا + TLS صريح + قائمة مفاتيح بيضاء)؛ وسلاسل الاتصال العامة تُصفَّر داخل منسّق الاختبار ولا تُستعمل أبدًا، وعند رفض البوابة تظهر أسطر `SKIP` بدل الفشل.
- **فحوص المصادقة عبر HTTP:** تغطي CSRF والـcredentials في CORS وحدّ محاولات الدخول وسياسة الخروج، بلا اتصال بقاعدة بيانات.
- **شهادة HTTPS:** شهادة HTTPS في الاختبارات تأتي من `TestHttpsCertificate.Create()` (`backend/Kemra.Api.Tests/TestHttpsCertificate.cs`): تُفضَّل على Windows شهادة تطوير `localhost` قائمة وصالحة تُقرأ فقط من مخزن `CurrentUser/My` عند وجودها، وإلا تُنشأ شهادة اختبار ذاتية التوقيع مؤقتة في الذاكرة (`CN=localhost`)؛ لا تُضاف شهادة جديدة إلى مخزن ثقة Windows، ويقبلها عميل الاختبار فقط برد تحقق شهادة خاص بالاختبار.
- **فحص Development على HTTP:** أُضيف فحص منفصل على `http://127.0.0.1` في `Development` يثبت أن `GET /api/v1/admin/auth/csrf` يرد `200` وليس `500`، لأن الخادم المحلي يعمل على http بينما الإنتاج يبقى خلف HTTPS.
- **رمز الخروج و`dotnet test`:** يخرج برمز `0` عند النجاح و`1` عند الفشل. لا يوجد `dotnet test` لأن حزم `Microsoft.NET.Test.Sdk`/xUnit غير متوفرة في كاش NuGet المحلي.

تفاصيل ما تغطيه فحوص كل شريحة (قيود الكتالوج والمخزون والطلبات وIdentity والبنرات والإعدادات والخصومات) موثقة في [`docs/BACKEND_DATA_MODEL.md`](../docs/BACKEND_DATA_MODEL.md) (أقسام الشرائح والقيود) وفي ملفات الفحوص نفسها داخل `Kemra.Api.Tests/`؛ وسجل نتائج التشغيل والأدلة التاريخية محفوظ في [`docs/BACKEND_ROADMAP.md`](../docs/BACKEND_ROADMAP.md) دون تغيير.

## البنية

| المسار | الغرض |
|---|---|
| `Kemra.Api/` | تطبيق ASP.NET Core Web API، الهدف `net10.0`. |
| `Kemra.Api/Program.cs` | نقطة الدخول. |
| `Kemra.Api/KemraApi.cs` | بناء التطبيق وخط الأنابيب المشترك مع الاختبار، وتسجيل `KemraDbContext`. |
| `Kemra.Api/Data/KemraDbContext.cs` | نموذج EF Core وعلاقات الكتالوج والمخزون والطلبات والبنرات والإعدادات والخصومات والأطراف (Batch 1: عملاء/موردون) وIdentity وقيودها عبر Fluent API. |
| `Kemra.Api/Catalog/VariantOptionsFingerprint.cs` | حساب `OptionsKey`/`OptionsHash` من معرّفات القيم لا من أسماء العرض. |
| `Kemra.Api/Models/` | كيانات الكتالوج والمخزون والطلبات والبنرات والإعدادات والخصومات والأطراف (Batch 1)، و`ApplicationUser`/`ApplicationRole`. واجهات Batch 1 الإدارية في `Endpoints/CustomersEndpoints.cs` و`Endpoints/SuppliersEndpoints.cs` تحت `/api/v1/admin/customers|suppliers` (صلاحيات `customers.*`/`suppliers.*`، تدقيق PartyAudit مغلق عند الفشل، ETag/If-Match). Migration الأطراف مصدرية فقط وغير مطبقة على أي قاعدة (بوابة D9 للتجميع قبل تجميد المخطط). |
| `Kemra.Api/Endpoints/` | نقاط الوصول المصدرة (HTTP) — انظر `Kemra.Api/README.md` لعقد الـAPI التشغيلي. |
| `Kemra.Api/Endpoints/HealthEndpoints.cs` | endpoint الصحة تحت `/api/v1`. |
| `Kemra.Api/appsettings*.json` | إعدادات Development / Testing / Production. |
| `Kemra.Api.Tests/` | اختبارات Smoke وفحوص النموذج بدون حزم إضافية. |

## الإعدادات والصلاحية

- `Cors:AllowedOrigins` في `appsettings.Development.json` يسمح فقط بمنافذ Vite المحلية (`5173`، `4173`). في `Testing` و`Production` القائمة فارغة.
- لا توجد أسرار أو connection strings في المستودع، ولم تُضف إعدادات دائمة. مزوّد SQL Server مُهيّأ، ويُمرَّر `ConnectionStrings:Kemra` لعملية التشغيل عند الحاجة فقط. واجهات الكتالوج العامة تقرأ قاعدة البيانات عند توفير الاتصال؛ فحوص النموذج نفسها لا تفتح اتصالًا.
- مستند OpenAPI مُنشر في `Development` فقط؛ لا واجهة Scalar/UI في هذه المرحلة.
- قواعد حماية قواعد البيانات الدائمة (منها: `KemraDev` ليست قاعدة اختبار قابلة للتصفير، ولا migrations أو كتابات دون موافقة صريحة محددة لكل عملية) ملزمة كما في [`AGENTS.md`](../AGENTS.md) وMaster Roadmap §9.

## الحالة والتوثيق المرجعي

- **حالة التنفيذ الموحدة الحالية:** [Master Roadmap §2B](../docs/KEMRA_MASTER_ERP_ROADMAP.md) — هذا الملف لا يكررها.
- **نموذج البيانات والقيود والفهارس:** [`docs/BACKEND_DATA_MODEL.md`](../docs/BACKEND_DATA_MODEL.md).
- **سجل التنفيذ والأدلة والتاريخ** (بما فيه دفعات التحسين المؤرخة وخطوات المصادقة): [`docs/BACKEND_ROADMAP.md`](../docs/BACKEND_ROADMAP.md) — يُحفظ كما هو دون إعادة صياغة.
- **عقد الـAPI التشغيلي** (Health، مصادقة الأدمن، CSRF، OpenAPI): [`Kemra.Api/README.md`](Kemra.Api/README.md).
- حالة تطبيق الـMigrations على أي قاعدة حية: **Needs Verification** (Master §2B صف 2a) — لا يُستدل على التطبيق من وجود ملفات الـMigration.
