# Kemra.Api

ASP.NET Core 10 Web API (`net10.0`). يشمل المرحلة 1 والجزء الأول من المرحلة 2: إعداد EF Core لمزوّد SQL Server ونماذج الكتالوج وعلاقاتها، دون قاعدة بيانات أو migrations.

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

## توثيق API

قالب ASP.NET Core 10 يوفّر مستند OpenAPI بصيغة JSON على:

```text
GET /openapi/v1.json
```

المستند مُفعّل في بيئة `Development` فقط، ويحتوي عملية `GetHealth` للمسار `/api/v1/health`. لا واجهة Scalar/UI محليًا في هذه المرحلة.

## نموذج الكتالوج

- `Data/KemraDbContext.cs` يعرّف العلاقات والقيود والفهارس بـFluent API.
- `Models/` يحتوي الكيانات: `Audience`, `Category`, `Collection`, `Product`, `ProductCollection`, `ProductOptionGroup`, `ProductOptionValue`, `Variant`, `VariantOptionValue`, `MediaAsset`, `ProductImage`.
- `Catalog/VariantOptionsFingerprint.cs` يحسب `OptionsHash` من معرّفات مجموعات وقيم الخيارات بعد ترتيبها، لا من `Label` أو أسماء الألوان. الفهرس الفريد `(ProductId, OptionsHash)` يمنع تكرار التركيبة.
- `VariantOptionValue` له مفتاح `(VariantId, GroupId)` ومفاتيح أجنبية مركّبة تمنع اختيار قيمة أو Variant من منتج آخر.
- `MediaAssets` يحفظ بيانات الملف ومفتاحه ورابطه فقط؛ لا توجد بايتات صورة أو فيديو في SQL Server.
- الأموال `decimal(18,2)`.

لا توجد جداول فعلية ولا migrations ولا اتصال بقاعدة بيانات في هذه الخطوة.

## التشغيل

```sh
dotnet run --project Kemra.Api
```

المنفذ والبيئة في `Properties/launchSettings.json` (`http://localhost:5080`, `Development`). التفاصيل الكاملة في [`../README.md`](../README.md).

## ملاحظات

- كل المسارات تحت بادئة قابلة للإصدار `/api/v1`.
- CORS يقرأ `Cors:AllowedOrigins` من الإعدادات؛ البيئة الافتراضية لا تسمح بأي origin.
- لا أسرار ولا connection strings هنا؛ يُوفَّر `ConnectionStrings:Kemra` لاحقًا من بيئة التشغيل عند الحاجة.
- لم تضف بعد: المخزون، الطلبات، الخصومات، Identity، رفع الوسائط، أو endpoints الكتالوج.
