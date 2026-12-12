# Kemra.Api

ASP.NET Core 10 Web API (`net10.0`) — الكتالوج والمخزون والطلبات والخصومات والبنرات والإعدادات والوسائط ومصادقة الأدمن، بلا دفع إلكتروني أو شحن خارجي أو حسابات عملاء (انظر الحالة الموحدة في [Master Roadmap §2B](../../docs/KEMRA_MASTER_ERP_ROADMAP.md)). إعداد EF Core لمزوّد SQL Server، و27 جدولًا في النموذج، مع 13 ملف migration مصدرية في `Data/Migrations/`؛ **حالة تطبيقها على أي قاعدة حية: Needs Verification** (Master §2B صف 2a) — لا يُستدل على التطبيق من وجود الملفات، ولا تُطبَّق أي migration دون خطة وموافقة صريحة.

هذا الملف هو مرجع **عقد الـAPI التشغيلي** (Health، المصادقة، CSRF، OpenAPI). تفاصيل المخطط والقيود في [`docs/BACKEND_DATA_MODEL.md`](../../docs/BACKEND_DATA_MODEL.md)، وأدلة التنفيذ وتاريخه في [`docs/BACKEND_ROADMAP.md`](../../docs/BACKEND_ROADMAP.md)، وحالة التنفيذ الموحدة في [Master Roadmap §2B](../../docs/KEMRA_MASTER_ERP_ROADMAP.md).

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
- `POST /api/v1/admin/auth/login`: جسم `{ "email": "...", "password": "..." }`؛ يتطلب CSRF صالحًا. يستخدم `SignInManager.CheckPasswordSignInAsync` مع `lockoutOnFailure: true` ثم يتحقق من دور `Owner`، ولا يصدر كوكي الجلسة إلا بعد نجاح الاثنين. أي فشل (بريد غير معروف، كلمة خطأ، قفل، أو دور غير Owner) يعطي `401` عامًا؛ أخطاء المخزن تعطي `503` عامًا. عند إيميل غير معروف تُشغَّل تجزئة وهمية عبر `PasswordHasher` لتقارب زمن الرد من كلمة مرور خاطئة، دون تغيير الرسالة أو الكشف عن وجود الحساب. مسار الدخول محدد بـ5 محاولات/دقيقة لكل IP ويرد `429` بعدها.
- `GET /api/v1/admin/auth/session`: محمي بـ`AdminOwnerOnly`؛ يرد `{ "authenticated": true }` فقط، بلا بريد أو دور أو معرّف. المجهول يحصل على `401` وغير Owner على `403`.
- ما من ردّ دخول أو خروج يعيد CSRF؛ بعد أي تغيير جلسة يجب طلب `GET /api/v1/admin/auth/csrf` من جديد، وهو يصدر رمزًا مناسبًا للهوية الحالية.
- `POST /api/v1/admin/auth/logout`: محمي بسياسة `AdminOwnerOnly` وCSRF.
- كوكي الجلسة `HttpOnly` و`SameSite=Lax` مع مدة 8 ساعات وتمديد منزلق عند النشاط. سياسة `Secure` هي `SameAsRequest` في `Development` لأن الخادم المحلي يعمل على `http://localhost:5080`، و`Always` في غير `Development` لأن الإنتاج يجب أن يكون خلف HTTPS؛ لذلك لا يرفض `GET .../csrf` على http محليًا. فحوص smoke الأساسية التي تحتاج HTTPS تعمل على `https://127.0.0.1` — شهادة HTTPS في الاختبارات تأتي من `TestHttpsCertificate.Create()` (`backend/Kemra.Api.Tests/TestHttpsCertificate.cs`): تُفضَّل على Windows شهادة تطوير `localhost` قائمة وصالحة تُقرأ فقط من مخزن `CurrentUser/My` عند وجودها، وإلا تُنشأ شهادة اختبار ذاتية التوقيع مؤقتة في الذاكرة (`CN=localhost`)؛ لا تُضاف شهادة جديدة إلى مخزن ثقة Windows، ويقبلها عميل الاختبار فقط برد تحقق شهادة خاص بالاختبار — مع فحص منفصل على http في Development. تنبيه CodeQL على سطر `Development` مقصود لأن إعداد `SameAsRequest` محصور ببيئة `Development` المحلية (الخادم المحلي على http) بينما تبقى البيئات غير Development على `Always` خلف HTTPS، وهو محدود بالتطوير والاختبارات ولا ينطبق على الإنتاج.
- CORS يسمح بالـcredentials فقط مع `Cors:AllowedOrigins` (أربعة origins في `Development`)، بلا wildcard. لا توجد مسارات تسجيل أو استعادة كلمة مرور أو 2FA أو إدارة حسابات عبر HTTP.
- **مؤجل:** إثبات تسجيل دخول ناجح بكلمة مرور حقيقية مقابل مخزن Identity على قاعدة منفصلة؛ فحوص المشروع الحالية تختبر البنية وCSRF وCORS والـrate limit وسياسة الخروج دون قاعدة بيانات.

هذا هو **Owner Authentication** فقط؛ الصلاحيات الدقيقة متعددة الأدوار (RBAC) غير منفذة — انظر Master §2B صفوف 3 و5.

## توثيق API

قالب ASP.NET Core 10 يوفّر مستند OpenAPI بصيغة JSON على:

```text
GET /openapi/v1.json
```

المستند مُفعّل في بيئة `Development` فقط، ويحتوي المسارات المسجلة حاليًا (الصحة والكتالوج العام والإداري والطلبات والخصومات والإعدادات والوسائط والمصادقة). لا واجهة Scalar/UI محليًا في هذه المرحلة.

## نموذج البيانات والشرائح

تفاصيل الكيانات والعلاقات والقيود والفهارس لكل شريحة (الكتالوج، المخزون، الطلبات، Identity، البنرات، StoreSettings، الخصومات) موثقة في [`docs/BACKEND_DATA_MODEL.md`](../../docs/BACKEND_DATA_MODEL.md) — هذا الملف لا يكررها. سجل تنفيذ كل شريحة وأدلته المؤرخة محفوظ في [`docs/BACKEND_ROADMAP.md`](../../docs/BACKEND_ROADMAP.md).

## التشغيل

```sh
dotnet run --project Kemra.Api
```

المنفذ والبيئة في `Properties/launchSettings.json` (`http://localhost:5080`, `Development`). التفاصيل الكاملة (المتطلبات، البناء، الاختبارات، بوابة اختبارات SQL) في [`../README.md`](../README.md).

## ملاحظات تشغيلية

- كل المسارات تحت بادئة قابلة للإصدار `/api/v1`.
- CORS يقرأ `Cors:AllowedOrigins` من الإعدادات؛ البيئة الافتراضية لا تسمح بأي origin.
- `AllowedHosts: "*"` في `Development` من `appsettings.json`؛ `Production` يتطلب hosts صريحة وغير `*` عبر `AllowedHosts`؛ تحديد دومين `Production` قرار مفتوح، مع HTTPS redirection وHSTS وForwardedHeaders المفعلة في غير Development. حد الدخول المعتمد على IP يحتاج ضبط proxy صحيحًا خلف أي reverse proxy.
- لا أسرار ولا connection strings هنا، ولم يُضف إعداد دائم؛ يُمرَّر `ConnectionStrings:Kemra` لعملية التشغيل عند الحاجة فقط (عبر متغيرات بيئة أو أسرار مضيفة آمنة).
- حالة الـMigrations: 15 ملفًا مصدرية؛ تطبيقها على `KemraDev` تم التحقق منه بقراءة مأذونة (2026-12-11) (Master §2B صف 2a). الأدلة التاريخية المؤرخة على قواعد اختبار محفوظة في [`docs/BACKEND_ROADMAP.md`](../../docs/BACKEND_ROADMAP.md) كما هي — لا تُقرأ كحالة قاعدة حية حالية، ويُلزم إعادة قراءة سجل الـMigrations الحي قبل أي تطبيق وبموافقة صريحة.

## الحالة والقيود المعروفة

- **حالة التنفيذ الموحدة الحالية:** [Master Roadmap §2B](../../docs/KEMRA_MASTER_ERP_ROADMAP.md) — لا تُكرَّر هنا.
- `ListAdminOrders` يعيد أحدث 200 طلبًا؛ التقارير الحالية ليست all-time.
- `StoreSettings` و`Category`/`Collection`/`Discount` تحمل `RowVersion` منذ PH01 #14؛ واجهة StoreSettings الحالية لا تعرض ETag/If-Match بعد فآخر حفظ يكسب على مستوى API.
- تحقق التزامن الموثق (C-01/C-02) محصور بنطاقه المعلن على SQL Server اختباري؛ باقي سيناريوهات التزامن والتشغيل الإنتاجي غير موثقة.
- `npm run build` للإنتاج يتطلب `VITE_API_BASE_URL` خارجيًا صريحًا.
