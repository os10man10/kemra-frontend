# Kemra Backend

هيكل ASP.NET Core Web API مستقل عن تطبيق React/Vite في جذر المستودع. يتضمن المرحلة 1 والجزء الأول من المرحلة 2: إعداد EF Core لمزوّد SQL Server ونماذج الكتالوج وعلاقاتها. **لا توجد قاعدة بيانات أو migrations أو endpoints كتالوج أو ربط بالواجهة بعد.**

## المتطلبات

- .NET SDK 10.0.x (تم التحقق محليًا: `10.0.404`) مع ASP.NET Core Runtime 10.0.15 أو أحدث في نفس الإصدار الرئيسي.
- حزم EF Core/SQL Server متوفرة في كاش NuGet المحلي بالإصدار `10.0.15`؛ لا استعادة من الإنترنت مطلوبة.
- لا يحتاج البناء أو التشغيل أو الاختبار إلى SQL Server أو أي خدمة خارجية في هذه الخطوة.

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

المشروع `Kemra.Api.Tests` تطبيق console بدون حزم اختبار خارجية. يشغّل نفس خط أنابيب التطبيق على Kestrel بمنفذ ديناميكي، ويتحقق من `/api/v1/health` ومستند OpenAPI، ثم يفحص نموذج EF Core وبصمة خيارات الـVariant دون فتح اتصال بقاعدة بيانات. يخرج برمز `0` عند النجاح و`1` عند الفشل. لا يوجد `dotnet test` لأن حزم `Microsoft.NET.Test.Sdk`/xUnit غير متوفرة في كاش NuGet المحلي.

الفحوص المضافة للكتالوج:

- نفس الخيارات بترتيب مختلف تعطي نفس `OptionsHash`، واختلاف معرّف قيمة أو مجموعة يغيّره.
- رفض قيمتين من نفس المجموعة في Variant واحد.
- فهرس فريد `(ProductId, OptionsHash)`، ومفتاح `(VariantId, GroupId)` يمنع تكرار مجموعة في Variant.
- مفاتيح أجنبية مركّبة تمنع اختيار قيمة أو Variant من منتج آخر.
- أعمدة الأموال `decimal(18,2)`، و`MediaAssets` بلا بايتات ملف.

## البنية

| المسار | الغرض |
|---|---|
| `Kemra.Api/` | تطبيق ASP.NET Core Web API، الهدف `net10.0`. |
| `Kemra.Api/Program.cs` | نقطة الدخول. |
| `Kemra.Api/KemraApi.cs` | بناء التطبيق وخط الأنابيب المشترك مع الاختبار، وتسجيل `KemraDbContext`. |
| `Kemra.Api/Data/KemraDbContext.cs` | نموذج EF Core وعلاقات الكتالوج وقيوده عبر Fluent API. |
| `Kemra.Api/Catalog/VariantOptionsFingerprint.cs` | حساب `OptionsKey`/`OptionsHash` من معرّفات القيم لا من أسماء العرض. |
| `Kemra.Api/Models/` | كيانات الكتالوج فقط. |
| `Kemra.Api/Endpoints/HealthEndpoints.cs` | endpoint الصحة تحت `/api/v1`. |
| `Kemra.Api/appsettings*.json` | إعدادات Development / Testing / Production. |
| `Kemra.Api.Tests/` | اختبار Smoke وفحوص النموذج بدون حزم إضافية. |

## الإعدادات والصلاحية

- `Cors:AllowedOrigins` في `appsettings.Development.json` يسمح فقط بمنافذ Vite المحلية (`5173`، `4173`). في `Testing` و`Production` القائمة فارغة.
- لا توجد أسرار أو connection strings في المستودع. مزوّد SQL Server مُهيّأ، ويمكن توفير `ConnectionStrings:Kemra` لاحقًا عبر متغيرات البيئة أو `dotnet user-secrets`. لا يقرأ أي endpoint قاعدة بيانات حاليًا.
- مستند OpenAPI مُنشر في `Development` فقط؛ لا واجهة Scalar/UI في هذه المرحلة.

## النطاق الحالي

- endpoint واحد عام: `GET /api/v1/health`.
- شكل أخطاء موحد وتسجيل افتراضي.
- نموذج كتالوج EF Core: `Audiences`, `Categories`, `Collections`, `Products`, `ProductCollections`, `ProductOptionGroups`, `ProductOptionValues`, `Variants`, `VariantOptionValues`, `MediaAssets`, `ProductImages`.
- **غير موجود بعد:** قاعدة بيانات أو migration، `Inventory`, `Orders`, `Discounts`, Identity، رفع وسائط، endpoints كتالوج، أو ربط بالفرونت إند.
