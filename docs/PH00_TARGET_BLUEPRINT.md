# KEMRA — PH00 Target Blueprint (Step 2B historical text + Step 2D revised blueprint)

**Document type:** PH00 design reference only. This is **not** a Roadmap and
creates no authority over phases, priorities, decisions, or verified status.
The sole authoritative roadmap remains
[`KEMRA_MASTER_ERP_ROADMAP.md`](KEMRA_MASTER_ERP_ROADMAP.md) (Master Phases
PH00–PH15, §2B verified status, §8 decisions). Supporting technical
documentation and the execution tracker remain subordinate to it.

**Contents and precedence within this file:**

- **Part I** reproduces the Step 2B blueprint text *as previously reviewed*,
  without distortion. It is the **historical, uncorrected** previous version,
  preserved for traceability only. Do not implement from Part I where Part II
  corrects it.
- **Part II** is the **Revised Blueprint**, integrating the approved
  corrections C‑01…C‑06 from the Step 2C consistency review. Part II is the
  basis for owner review and any later approval or detailing step. It is
  **not** final adoption by itself: no open policy decision is decided by
  this document, in particular **O3/O4/O6/O7/O8/O9/O13/O17 remain open**
  wherever marked.

Conventions: **[EXISTS]** implemented in current code · **[EXTEND]** exists
and is extended · **[NEW]** target only, not in code · **[DECISION: ADR‑Ox]**
blocked or conditioned on that open Master decision. Keys remain `int`
identity consistent with the current model; money is `decimal(18,2)`;
currency columns on new monetary entities remain conditional on ADR‑O16.
**Reconciliation update (2026-12-11, documentation only):** ADR‑O16 was
decided by the owner on 2026-12-10 (Master §8.1) — EGP is the only active
operating/accounting currency initially; NEW monetary amounts are stored as
integer piasters (minor units) using integer types (e.g. BIGINT/long) with
two-decimal deterministic calculation and no binary floating-point for
money, and financial documents retain an explicit currency-code snapshot.
Historical `decimal(18,2)` columns are **not** automatically redesigned or
converted in this stage; any historical conversion requires a separate
migration plan and separate approval. FX conversion and multi-currency
accounting remain disabled pending separate approval. Wherever this
blueprint marks currency handling as conditional on ADR‑O16, read it
under that decided policy.
No live-database state is asserted anywhere in this document (§2B row 2a
remains **Needs Verification**).
**Alignment update (2026-12-12, documentation only):** Batch 1 party master
data (`Customers`, `CustomerContacts`, `CustomerAddresses`,
`ContactChallenges` for VerifyContact, `Suppliers`, `SupplierContacts`,
`SupplierAddresses`, nullable `Orders.CustomerId`) is now implemented **in
source** per the Master Roadmap (§2B #6/#15 Partially Done) — contact details
live in the dedicated `CustomerContacts` table, not as fields on `Customers`.
This does not adopt the deferred blueprint items: guest-order linking
execution, `GuestOrderLinks`, and customer accounts/social authentication
remain future work. The Batch 1 migration is source-only and unapplied; live
database state remains unverified here. Batch 1 source implementation was
formally closed 2026-12-12 (source only, READY WITH EXPLICIT DEFERRED GATES —
see Master §2B/§8.1; no live-database readiness is implied).

---

# Part I — Step 2B Blueprint (historical, uncorrected)

> Preserved verbatim in substance from PH00 Step 2B. Superseded by Part II
> where the two differ (C‑01…C‑06). Do not implement from this part.

## I.1 Executive Summary (Step 2B)

التصميم التالي يحوّل Master §4 من ملخص اتجاهي إلى Blueprint كامل قابل للتحقق، على قاعدة الواقع المثبت في Step 1: نواة عاملة (كتالوج + مخزون موقع واحد + طلبات COD ضيف + خصومات + هوية Owner) منفذة بكود وفحوص، وبقية منظومة ERP/المحاسبة **تصميم مستهدف فقط**. البنية: **Modular Monolith** (ADR‑A2) بحدود وحدات منطقية وملكية جداول صارمة داخل عملية واحدة؛ المعاملات العابرة للوحدات بملكية منسّقٍ واحد للاستعمال + Outbox معاملاتي للتأثيرات غير المتزامنة؛ والمالية بمصدرَي حقيقة منفصلين لا يندمجان أبدًا — سجل مدفوعات تشغيلي (Payments) ودفتر أستاذ متوازن غير قابل للتعديل (Accounting) تُربطهما مراجع قابلة للتتبع. كل ما لم تعتمده أنت كمقترح موسوم **[مقترح]**، وما يحكمه قرار مفتوح موسوم **[قرار: ADR‑Ox]**.

## I.2 Target Architecture (Step 2B)

### I.2.1 الوحدات وملكية البيانات

| الوحدة | تملك (الكتابة) | لا تملك / ممنوع عليها |
|---|---|---|
| Identity & Access (أدمن) | مستخدمو/أدوار/صلاحيات الإدارة، جلساتها | أي هوية عميل (ADR‑A3 فصل تام) |
| Customers | حسابات العملاء وعناوينها وتحقق الاتصال وروابط الضيوف | لقطة الطلب التاريخية (تبقى نسخة عند الطلب) |
| Catalog & Pricing | تصنيفات/مجموعات/منتجات/خيارات/أسعار/وسائط | المخزون الفعلي والأسعار المجمّدة على الطلبات |
| Discounts | أكواد وقواعد الأهلية وسجل استخدامات ملحق | حساب إجمالي الطلب النهائي (الطلب يعيد الحساب خادميًا) |
| Orders | رأس الطلب وبنوده ولقطاته وأحداثه ودورة حياته | حقيقة الدفع (Payments)؛ حركة المخزون (Inventory) |
| Inventory | الأرصدة لكل مستودع والحركات والحجوزات والجرد والتحويلات | قرار قبول الطلب (Orders) |
| Payments | المزودون والمحاولات والإثباتات وسجل المعاملات والـWebhooks والاستردادات | قيود GL (Accounting) |
| Shipping | الناقلون والمناطق وعروض الأسعار والشحنات وأحداث التتبع | سعر الشحن المجمّد على الطلب بعد الإنشاء |
| Procurement | الموردون والطلبات الداخلية وأوامر الشراء والاستلامات وفواتير الموردين | ترحيل المخزون (Inventory يملكه) وحسابات الدائن (Accounting) |
| Accounting | شجرة الحسابات والقيود والفترات والمصروفات والمطابقات | أي تعديل على سجل مدفوعات أو مستندات مصدر |
| Audit / Notifications / Outbox | سجل تدقيق immutable، رسائل Outbox، تسليمات إشعارات | منطق الأعمال المنتج للأحداث |
| Reporting / BI | قراءة فقط: تجميعات وكشوف | أي كتابة لمصادر الحقيقة |

### I.2.2 قواعد التواصل والمعاملات

- **قاعدة الكاتب الواحد:** كل جدول تكتبه وحدة واحدة فقط؛ بقية الوحدات تقرأ عبر خدمات الوحدة المالكة أو لقطات مجمدة موثقة. الكتابة العابرة تتم داخل معاملة واحدة يقودها مالك حالة الاستعمال (مثال: Orders تقود إنشاء الطلب وتستدعي Inventory للحجز وDiscounts للاستهلاك ضمن نفس الـTx).
- **لا معاملات موزعة:** داخل Monolith قاعدة واحدة؛ التأثيرات الخارجية (بوابات/ناقلون/إشعارات) تمر حصرًا عبر Outbox معاملاتي يُكتب في نفس Tx العمل ثم يُسلَّم لاحقًا بـWorkers قابلة لإعادة المحاولة — فقدان العملية بين الالتزام والإرسال لا يفقد الأثر.
- **Idempotency إلزامية** عند كل حدّ قابل لإعادة المحاولة: مفتاح Idempotency عند الطلبات (موجود)، مفتاح فريد لكل معاملة دفع واسترداد، معرّف حدث مزود فريد لكل Webhook/حدث شحن، ومفتاح فريد لكل رسالة Outbox ولكل قيد محاسبي مُنتج من مصدر (انظر §7).
- **Concurrency:** ‏RowVersion/تحديثات شرطية على الأرصدة والأكواد والطلبات والحسابات والقيود المسودة؛ تعارض = 409/412 موثق لا كتابة صامتة (نمط موجود حاليًا على Product/Inventory/Order/Banner ويُعمَّم تصميميًا).
- **Background Processing:** Workers بسحب مؤجّر (leases) وbackoff أسي وسقف محاولات ورسائل مسمومة مرئية كـDead‑Letter؛ العمل مكرر-آمن بمفاتيح Idempotency (PH13).

### I.2.3 مصادقة وتفويض

هويتان منفصلتان بنائيًا (ADR‑A3): **إدارة** (Identity الحالية: Owner اليوم، وأدوار/صلاحيات دقيقة PH02 لاحقًا، كل قرار حساس خلف سياسة خادمية وتدقيق) و**عملاء** (PH03: طريقة غير محسومة ADR‑O17؛ حتى اعتمادها يبقى Guest checkout وحده مفعّلًا، ولا ربط لطلب ضيف إلا بإثبات ملكية وسائط الاتصال الأصلية مع تدقيق كل ربط ADR‑A4). المتصفح لا يملك أي صلاحية؛ كل تحديث إداري عبر Backend بسياسة صريحة (نمط `AdminOwnerOnly` الحالي يُستبدل تدريجيًا بمصفوفة صلاحيات دنيا).

### I.2.4 Audit وعدم القابلية للتعديل

`AuditLogs` ملحق (actor/action/entity/before‑after مُنقّح/reason/correlation) لكل ربط واعتماد وتغيير حساس وترحيل/إغلاق فترة. سجلات مالية وحركية ملحقة بطبيعتها: ‏PaymentTransactions ‏وInventoryMovements ‏وJournalEntryLines المرحلة **لا تُعدَّل ولا تُحذف**؛ التصحيح بقيد عكسي/تسوية مرجعية. لقطات الأسعار/العملاء/عروض الشحن مجمدة وقت الحدث ولا تتأثر بتغيرات لاحقة.

## I.3 Module Boundaries (Step 2B)

```
Customers ──(مرجع اختياري)──▶ Orders ◀──(حجز/تحرير)── Inventory ◀──(ترحيل استلام)── Procurement
                                 │  ▲ ingest Webhooks        ▲ إحصاء/تحويلات
                Discounts ───────┘  │                        │
                                 ▼  │                        ▼
                              Payments ──(أحداث مصدر)──▶ Accounting ◀──(مصروفات/دائن/مدين)── Procurement/Customers
                                 │                        ▲
                                 └── Shipping (أحداث) ────┘   (كل الوحدات تنتج Outbox → Audit/Notifications/Outbox)
Catalog ──(لقطات منتج/سعر)──▶ Orders        Reporting ──(قراءة فقط)── كل الوحدات
Identity/Admin ──(مصادقة/تفويض)── كل الوحدات الإدارية
```

- **مسموح:** Orders يستهلك Inventory/Discounts/Payments/Shipping عبر خدماتها داخل Tx منسقة؛ Accounting يستهلك **أحداثًا** من Payments/Orders/Inventory/Procurement ولا يستدعيها عكسيًا؛ Reporting يقرأ جداول التشغيل مباشرة بلا كتابة.
- **ممنوع:** كتابة جدول وحدة أخرى؛ اشتقاق حالة دفع/محاسبة من حالة طلب؛ محاسبة تستورد منطق تشغيلي أو العكس؛ أي اعتماد دائري (Payments لا تعرف Accounting إلا عبر حدث مصدر، وAccounting لا تعرف إلا مرجع المصدر).
- **DbContext:** الوضع الحالي Context واحد بملكية منطقية؛ التصميم يبقيه كذلك في Monolith (حدود على مستوى الخدمات/الجداول لا قواعد منفصلة)، مع إمكانية فصل لاحق كقرار معماري مستقل — غير محسوب الآن.

## I.4 Entity Catalog (Step 2B)

المفاتيح بلا تغيير عن الموجود: `int` هوية للكيانات الحالية؛ النقود `decimal(18,2)`؛ ‏RowVersion حيث يلزم. **[EXISTS]** منفذ حاليًا، **[EXTEND]** قائم ويُوسَّع، **[NEW]** مستهدف. العملة على الحقول النقدية الجديدة مشروطة بـADR‑O16 ‏[قرار] (حقل `CurrencyCode char(3)` لقطة حيث يلزم وفق §4).

### I.4.1 Identity & Access
`AspNet*` ‏[EXISTS] — 7 جداول. جديد تصميميًا: استعمال Claims/Policies لصلاحيات دقيقة بلا جداول جديدة حتمًا؛ حذف: تقييدي (Restrict) لحماية التدقيق؛ ‏RowVersion غير مطبقة على Identity (اعتماد security‑stamp الحالي).

### I.4.2 Customers (PH03) — [NEW]
`Customers` (بريد/هاتف مطبّعان، علما تحقق، حالة، RowVersion)، ‏`CustomerAddresses`، ‏`CustomerContactVerifications` (سر مجزأ قصير العمر)، ‏`GuestOrderLinks` (OrderId فريد، طريقة، LinkedAt/By). ‏[EXTEND] ‏`Orders.CustomerId` اختياري لاحقًا؛ اللقطة تبقى. الاحتفاظ: سياسة ADR‑O10 ‏[قرار]. **ملاحظة إحلال (Batch 1، 2026-12-12):** الشكل المنفذ لاتصال العميل هو جدول `CustomerContacts` مخصص (بريد/هاتف متعددان مطبّعان مع تحقق لكل اتصال) إضافة إلى `CustomerAddresses` — انظر `BACKEND_DATA_MODEL.md`؛ الوصف أعلاه هو ملخص الهدف قبل Batch 1، مع بقاء هوية `CustomerId` الثابتة ولقطات الطلب دون تغيير.

### I.4.3 Catalog & Pricing — [EXISTS]+[EXTEND]
11 جدولًا قائمة (Audiences…MediaAssets) + Banners. امتداد: أعمدة عملة الأسعار **إن** حُسم ADR‑O16 متعدد العملات [قرار]؛ بدونها تبقى الأسعار بعملة متجر واحدة مجمدة `CurrencyCode` على الطلب. حذف: مقيد للمنتجات المُباعة (أرشفة لا حذف)؛ ‏RowVersion على Product (+ Variant مستهدف PH01).

### I.4.4 Discounts — [EXISTS]+[EXTEND]
`Discounts` قائمة. جديد: `DiscountProducts/DiscountCollections` (N:M أهلية، PK مركب)، `DiscountUsages` سجل ملحق (`OrderId` فريد، حالة Consumed/Released، مبلغ مجمد) يشتق منه العداد أو يُصان ذريًا مع مطابقة. حدود لكل عميل (FK→Customers بعد PH03)، سقف مبلغ، سياسة stacking — كلها [قرار جزئيًا في PH09]. استرجاع exactly‑once عند الإلغاء/الاسترداد [قرار ADR‑O8 للاسترداد].

### I.5 Orders — [EXISTS]+[EXTEND]
`Orders` (رقم فريد، حالة طلب/دفع/تنفيذ منفصلة، مفتاح Idempotency فريد، `RequestHash nchar(64)`، RowVersion، `CustomerId?` لاحق PH03، مراجع دفع/شحن مستقبلية لاحقًا)، ‏`OrderCustomerSnapshots` (PK=OrderId)، ‏`OrderItems` (لقطات كاملة) — [EXISTS]؛ ‏`OrderEvents` + أعمدة فاعل/ارتباط [EXTEND PH06]. الحذف ممنوع على التاريخي؛ الإلغاء حالة لا حذف.

### I.6 Inventory & Warehouses — [EXISTS]+[EXTEND]
`Inventories` و`InventoryMovements` قائمتان أحاديّتا الموقع. مستهدف: `WarehouseId` على الرصيد initial ‏(عمود افتراضي، PH05)، `Warehouses`/`StockCounts(+Lines)`/`Transfers(+Lines)` [NEW]، `InventoryReservations` صريحة عند الحاجة لشحنات متعددة/جزئية. قيد مركزي: ‏`0 ≤ Reserved ≤ OnHand` لكل (مستودع، وحدة بيع) يُفرض شرطيًا؛ المتاح محسوب لا مخزن. الحركات ملحقة immutable بمرجع (طلب/استلام/جرد).

### I.7 Procurement & Suppliers — [NEW] (PH10)
`Suppliers` (terms دفع)، `PurchaseRequisitions` (+Lines، حالة اعتماد)، ‏`PurchaseOrders` (+Lines أسعار مجمدة)، ‏`GoodsReceipts` (+Lines تنشر مخزونًا عند الترحيل)، ‏`SupplierInvoices` (مطابقة ثلاثية)، ‏`SupplierReturns`. حذف تقييدي على المستندات المرحلة؛ فصل طالب/معتمد حيث تفرضه السياسة [قرار سياسة اعتماد].

### I.8 Payments, Transactions & Refunds — [NEW] (PH07)

| الكيان | جوهر | قيود |
|---|---|---|
| `PaymentProviders` | Code فريد، Type ‏gateway/manual/cod، مفعّل، **مرجع سر + إصدار مفتاح** (لا نص صريح) | — |
| `Payments` | OrderId، مزود، طريقة، مبلغ/عملة [قرار O16]، حالة مشتقة | N لكل طلب (الكاردينالية رهينة ADR‑O4 [قرار]) |
| `PaymentAttempts` | رقم محاولة فريد، مرجع مزود | FK→Payment |
| `ManualPaymentProofs` | نوع محفظة (Vodafone/Etisalat/InstaPay)، حالة مراجعة، مراجع/سبب | إثبات ≠ نجاح (ADR‑A6) |
| `PaymentTransactions` | سجل ملحق: authorize/capture/void/refund/COD‑collected، مفتاح Idempotency فريد | immutable |
| `WebhookEvents` | معرّف حدث مزود فريد (مع المزود)، بصمة حمولة، حالة معالجة/محاولات | معالجة مكررة = no-op |
| `Refunds` | جزئي/كلي، مفتاح فريد، اعتمادات، مرجع حركة دفع عكسية | سياسة ADR‑O8 [قرار] |

### I.9 Shipping & Returns — [NEW] (PH08)
`ShippingProviders/Carriers`، مناطق/خدمات، `ShippingQuotes` (مبلغ/عملة/انتهاء/مرجع مزود، والمختار **يُلتقط على الطلب**)، ‏`Shipments` (متعددة للطلب، رقم تتبع فريد **لكل ناقل**)، ‏`ShipmentEvents` (معرّف حدث فريد)، حالات إلغاء/إرجاع. تسعير داخلي وقواعد مناطق [قرار ADR‑O5]، عمر العرض [ADR‑O12]، أول ناقل [ADR‑O2].

### I.10 Accounting & GL — [NEW] (PH11)

| الكيان | جوهر | قيود |
|---|---|---|
| `Accounts` | شجرة حسابات (أب/نوع/عملة [قرار]) | كود فريد؛ لا حذف بعد حركة |
| `JournalEntries` | دفتر، فترة، مصدر (نوع+معرّف+ارتباط)، حالة Draft/Posted، قيد عكس مرجعي | **مفتاح مصدر فريد للترحيل النشط** لمنع الترحيل المزدوج؛ مرحّل = immutable |
| `JournalEntryLines` | حساب، مدين/دائن (أحدهما صفر/موجب)، بُعدا عميل/مورد اختياريان، مصدر | توازن إجمالي القيد (انظر §5) |
| `FinancialPeriods` | بداية/نهاية، حالة، قافل/وقت قفل | لا ترحيل في فترة مغلقة |
| `Expenses` | تصنيف/مبلغ/مستند/فترة | ضمن Accounting (لا وحدة مستقلة) |
| Reconciliation records | ربط حركة دفع/بنك بقيد GL | تسوية لا دمج مفاهيمي (ADR‑A11) |

### I.11 AR/AP
أرصدة فرعية مشتقة من مستندات (فواتير عملاء من طلبات مدفوعة جزئيًا — رهينة ADR‑O4؛ وفواتير موردين PH10) تُطابَق مع حسابات GL مراقبة؛ ليست جداول أرصدة تُحرَّر يدويًا. ‏[قرارات: O4/O6/O13]

### I.12 Reconciliation & Reporting
لا جداول تشغيلية جديدة حتمًا: استعلامات/نماذج قراءة فوق Payments+Journal+مستندات المصدر مع فهارس عمرية؛ تقارير مالية (ميزان مراجعة/دخل/مركز مالي) بصيغ يقرها المالك لاحقًا [قرار O13 جزئيًا].

### I.13 Audit/Notifications/Outbox/Jobs — [NEW]
`AuditLogs` (فاعل، فعل، كيان، قبل/بعد مُنقّح، سبب، ارتباط؛ append‑only)، ‏`OutboxMessages` (تجميعة، نوع حدث، حمولة، محاولات، إعادة تالية، مفتاح فريد)، ‏`NotificationDeliveries` (قناة [قرار O15]، قالب، حالة، معرّف مزود). جداول Prep في PH01 والاستهلاك الكامل PH13.

## I.5 Relationships & Constraints (Step 2B)

- علاقتان ماليتان منفصلتان: ‏Order → Payments (N) → PaymentTransactions (سجل)؛ ومصادر (طلبات/دفعات/استلامات/مصروفات) → JournalEntries (نظام ترحيل واحد نشط لكل مصدر بقاعدة ترحيل محددة). لا FK من GL إلى سجل دفع والعكس — الربط مرجعي (Type+Id+Correlation) فقط.
- فريدات حاكمة: ‏OrderNumber، IdempotencyKey الطلب، حدث Webhook لكل مزود، تتبع شحنة لكل ناقل، كود خصم (بحسب collation ‏ADR‑O11 [قرار])، ‏OrderId في GuestOrderLinks وDiscountUsages، كود حركة دفع/استرداد، مفتاح Outbox، مفتاح ترحيل المصدر المحاسبي.
- فحوص DB: ‏OnHand/Reserved، كميات موجبة، مبالغ غير سالبة، حالة مدين/دائن لكل سطر قيد؛ والتوازن الكلي للقيد يُفرض معامليًا + فحص مطابقة دوري (لا يمكن لCHECK عادي جمع أسطر).
- حذف: Restrict افتراضيًا على كل ما يمس التاريخ المالي/المخزني؛ عام/أرشفة للكتالوج؛ لا حذف نهائي لمرحّل أو سجل أو روابط ضيوف.

## I.6 State Machines (Step 2B)

**Orders [مقترح مواءم للموجود + قرار ADR‑O7 للحالات النهائية]:** ‏Created → Confirmed → (Preparing → Shipped → Delivered) ‏| Cancelled؛ التنفيذ الحالي `Unfulfilled→Preparing→Shipped→Delivered` باقٍ. أي حالة «Paid» نهائية الفرز [قرار O7].

**Payments [مقترح؛ جزئي/أولوية/بوابة = O4/O3/O1]:** ‏Initiated → AwaitingProof (يدوي: Uploaded→Approved≠Paid وحده→Authorized) → Authorized → Captured → Paid؛ ‏COD: PendingCollection → Collected(=Paid)؛ فروع: Failed/Voided/PartiallyCaptured [مشروطة O4]. إثبات بلا اعتماد لا يغير حالة مالية (ADR‑A6).

**Shipments [مقترح؛ سياسة تسعير/ناقل O5/O2/O12]:** ‏Created → Labelled → HandedOver → InTransit → OutForDelivery → Delivered؛ فروع Cancelled/Returned [سياسة O8].

**Refunds [مقترح؛ سياسة O8]:** ‏Requested → UnderReview → Approved → Processing → Completed (+ Rejected)؛ الاكتمال بحركة دفع عكسية + قيد عكسي، لا بحذف قبض سابق.

**Purchase Orders [مقترح]:** ‏Draft → PendingApproval → Approved → PartiallyReceived → Received → Closed (+Cancelled قبل الاستلام).

**Goods Receipts [مقترح]:** ‏Draft → Posted (ينشر مخزونًا)؛ تصحيح المرحّل بمرتجع/تسوية جديدة لا تعديل.

**Journal Entries [مقترح من §4/PH11]:** ‏Draft → Posted (متوازن + فترة مفتوحة) → تنتهي بـReversedBy (قيد عكسي جديد)؛ حذف مسودة فقط.

**Financial Periods [مقترح؛ سلطة إعادة فتح O13]:** ‏Open → Closing → Closed؛ Reopened استثنائي موثق بفاعل مخوَّل، وإلا لا عودة.

## I.7 Cross-Module Workflows (Step 2B)

1. **طلب COD:** Checkout خادمي (أسعار/خصم/إجماليات) + Idempotency → إنشاء طلب ولقطات + حجز مخزون (شرطي، معاملة واحدة مع حركة Reserve) + استهلاك خصم ذري. COD يولد Payment مقصورة الانتظار دون حركة مالية.
2. **دفع إلكتروني:** نية دفع + محاولة عند المزود؛ Webhook موقّع يُستلم (فريد الحدث) فتُكتب حركة Capture وتُشتق حالة الدفع؛ Outbox يطلق أحداث ما بعد الدفع.
3. **إثبات يدوي:** رفع إثبات مقيد الوصول؛ اعتماد أدمن مدقق → Authorized فقط؛ الالتقاط بحركة منفصلة. لا مسار نحو Paid بالإثبات وحده.
4. **تحصيل COD:** تسجيل تحصيل صريح بحركة COD‑collected؛ قبله ليس Paid أبدًا (ADR‑A6).
5. **حجز وصرف مخزون:** حجز عند القبول، تحرير عند الإلغاء، تحويل Reserve→حركة عند الشحن — دائمًا بحركات قبل/بعد ومرجع طلب.
6. **مشتريات واستلام:** PO معتمد → استلام جزئي بنشر حركات مخزون + قيد دائن/مخزون لاحقًا عبر Accounting؛ فاتورة مورد تُطابق ثلاثيًا قبل الدفع.
7. **إرجاع واسترداد:** إرجاع مخزون بحركة عكسية مرجعية + Refund معتمد بحركة دفع عكسية + قيد عكسي؛ أي خطوة فاشلة تُعاد بـIdempotency لا تُضاعف.
8. **ترحيل محاسبي:** حدث مصدر من Outbox → محرك قواعد ترحيل حتمي يكتب قيدًا متوازنًا بمفتاح مصدر فريد داخل فترة مفتوحة؛ إعادة التسليم تصطدم بالفريد فلا ترحيل مزدوج.
9. **إغلاق فترة وتسوية:** تجميد ترحيلات الفترة، مطابقة GL مع سجلات الدفع/المستودعات الفرعية وكشوف البنك، تقارير مطابقة فروق — الفروق تُسوَّى بقيود لا بتعديل مرحّل.

## I.8 Migration & Implementation Strategy (Step 2B)

وفق ترقيم Master دون تغيير، و**لا افتراض تطبيق أي ترحيل حي** (الحالة الحية Needs Verification وتحتاج تصريح قراءة مستقل قبل أي تخطيط تطبيقي): ‏PH01 أسس إضافية (RowVersion + جداول Audit/Outbox ‏prep) ← PH02 صلاحيات ← PH04/PH05 إكمال/مستودعات (عمود افتراضي + تعبئة مخططة) ← PH06 مفردات حالة موسعة إضافية بعد O7 ← PH07 مدفوعات ← PH08 شحن ← PH09 خصومات موسعة ← PH10 مشتريات ← PH11 محاسبة ← PH12 تقارير ← PH13 إكمال معالجة الخلفية ← PH14/PH15. كل خطوة: إضافية متوافقة خلفيًا (أعمدة nullable/FK جديدة/لقطات محفوظة)، بلا حذف/استبدال بيانات قائمة، وكل ترحيل بخطة + نسخ احتياطي/خطة Down + استعلامات تحقق وموافقة صريحة لكل عملية (Master §9).

## I.9 Open Decisions Register (Step 2B)

| ID | السؤال | الخيارات (دون ترجيح) | يمنع إغلاق التصميم؟ | معلومات مطلوبة من المالك |
|---|---|---|---|---|
| ADR‑O11 | Collation نهائي | حساس/غير حساس مع منهج ترحيل | نعم (PH01 فهارس فريدة) | سياسة ترميز/حالة المقارنة المقبولة — **حُسمت معماريًا بقرار مالك 2026-12-12** (انظر Master §8.1): تطبيع تطبيقي موثوق + استراتيجية collation حتمية ضيقة مقترحة لأعمدة الهوية فقط عبر ترحيل مستقبلي غير منفذ؛ أدلة collation الفعلية للقواعد القائمة ما تزال UNKNOWN وبوابات منفصلة — **مُحدَّث:** القرار المرجعي الملزم في Master §8.1 (ADR-O11 حُسم بقرار مالك 2026-12-10، وقرار D9 المعماري النهائي 2026-12-12) |
| ADR‑O16 | عملة واحدة مجمدة أم متعددة | أحادية بإجراء تجميد أو متعددة بحقول وقواعد تحويل | نعم (PH01 عملة) | نطاق العملات وأسعار الصرف إن وجدت — **مُحدَّث:** حُسم في Master §8.1 بقرار مالك 2026-12-10 (عملة واحدة EGP؛ مبالغ جديدة بـpiasters صحيحة) — انظر Master §8.1 |
| ADR‑O17 | مصادقة عميل: كلمة/OTP/رابط سحري | ثلاثتها أو غيرها معمّد | نعم (إنشاء حساب PH03) | الطريقة + ربط الضيف |
| ADR‑O10 | احتفاظ/PII (عملاء/تدقيق/إثباتات) | مدد/تجهيل/أرشفة لكل فئة | جزئيًا (PH03/PH13) | مدد وفئات مسموح الاحتفاظ بها |
| ADR‑O7 | حالات طلب نهائية ومفردات | تصميم PH00 ثم تنفيذ الترحيل PH06 | لا للتصميم، نعم لتنفيذ PH06 | جدول الحالات النهائية |
| ADR‑O4 | دفعات جزئية مسموحة؟ | نعم (كاردينالية/حالات) أو لا | نعم لتصميم حالة أموال PH07 | موقف صريح |
| ADR‑O1/O2/O3 | أول بوابة/ناقل/أولوية مزودين | اختيار مزودين وأولوية رجوع | تنفيذ مساراتهما فقط | أسماء/بيئات اختبار |
| ADR‑O5/O12 | قواعد تسعير شحن وعمر عرض | مناطق/أوزان/عتبات/مدة | تنفيذ PH08 فقط | قواعد التسعير والمدة |
| ADR‑O8/O9 | استرداد/إلغاء بعد شحن وإعادة Webhook | سياسات حالات وإعادة | تنفيذ PH07/PH08 التفصيلي | سياسات الاسترداد والتواصل المتأخر |
| ADR‑O13 | أساس محاسبي/تقييم/فترات/سلطة إعادة فتح | استحقاق/نقدي، FIFO/متوسط…، تقويم إغلاق | تنفيذ PH11 (البنية تُصمم) | مرجعية محاسبية مختارة |
| ADR‑O6 | ضرائب/فوترة | حسابات وقواعد مرحلة لاحقة | ترحيل ضريبي PH11 فقط | سياسة ضريبية خارجية |
| ADR‑O14/O15/O18/O19 | Lockout/قنوات إشعار/وسائط وتخزين/مفتاح RequestHash | خيارات موثقة عند كلٍّ في §8.2 | تنفيذ تحسيناتها فقط | استراتيجية/مزود/مفتاح (G1 خيارات موثقة في U1) |

## I.10 Risks & Contradictions (Step 2B)

تكرار مصادر الحقيقة هو الخطر الأول (حالة دفع نصية يدوية مقابل سجل دفعات — المحلول تصميميًا: اشتقاق لا تحرير)؛ والدوائر المحتملة (Accounting↔Payments) تُمنع باتجاه أحداث أحادي؛ وتضارب حالات الطلب/الدفع/الشحن يُدار بآلات مستقلة ومطابقة لا بدمج؛ ومضاعفة الأثر المالي عند إعادة المحاولة تُمنع بالمفاتيح الفريدة وOutbox؛ والتوافق مع الحالي مضمون بإضافية التوسعات وعدم حذف أي بيانات — مع بقاء Collation/عملة/مصادقة/احتفاظ قراراتٍ تمنع تجميد تصميم كاملٍ حتى اعتمادك.

## I.11 PH00 Design Acceptance Checklist (Step 2B)

- [x] قرارات مصنفة block/not‑block في §8.2، وتعليقات §8.3 مسجلة
- [x] حدود الوحدات ومصادر الحقيقة ومخطط §4 (هذه الوثيقة — بانتظار اعتمادك لاعتبارها «مجمّدة»)
- [ ] تفصيل كل كيان §4 في `BACKEND_DATA_MODEL.md` (حقول/قيود/فهارس/حذف/تزامن) — الخطوة التالية بعد اعتماد هذا المخطط
- [ ] اعتماد استراتيجية بيانات الاعتماد والاحتفاظ (مرهون بـO10/O19 وغيرهما)
- [ ] خطط ترحيل نصية لكل مرحلة (لا ترحيلات) بموافقات منفصلة
- [ ] اعتماد مالك صريح لتجميد التصميم مسجل في §12 — **قرارك**

## I.12 Questions Requiring Owner Approval (Step 2B)

كل صف في §9 أعلاه، وبصورة عملية للخطوة التالية: (1) اعتماد هذا المخطط أساسًا لتفصيل DATA_MODEL؟ (2) أول مجموعة كيانات تُفصَّل (مقترحي الترتيبي: Audit/Outbox prep ثم Customers)؟ (3) حسم Collation والعملة ومصادقة العميل والاحتفاظ عند بلوغ مراحلها؟ (4) سياسات الدفع الجزئي وأول المزودين والحالات النهائية والاسترداد؟ (5) أساس المحاسبة والتقييم والفترات والضريبة قبل أي ترحيل؟ فضلًا عن أي موافقة منفصلة لأي فحص قاعدة بيانات أو ترحيل مستقبلي.

---

# Part II — Revised Blueprint (C‑01…C‑06 integrated)

> This part supersedes Part I where they differ. It is the basis for owner
> review and any later approval/detailing step; it is **not** final adoption
> by itself. Open policies remain open exactly as marked.

## II.1 Revised Executive Summary

يُبقي هذا التنقيح هيكل Step 2B وكل كياناته وحالاته وسير عمله وقراراته، ويصحح ست نقاط اتساق: هوية ترحيل دائمة لا تتحرر بالعكس (C‑01)؛ Paid مشتقة من سجل المدفوعات كمصدر حقيقة وحيد مع حظر الكتابة اليدوية على العرض (C‑02)؛ فصل سجل حركات التكلفة عن استراتيجية التقييم (C‑03)؛ دورة شحن/مرتجع مفصولة زمنيًا وفيزيائيًا (C‑04)؛ بروتوكول Inbox أمني/ترتيبي كامل (C‑05)؛ وحسم مصادر الحقيقة المزدوجة في التخصيصات والخصومات والحجوزات (C‑06).

## II.2 Updated Module Boundaries

كما في Step 2B §2.1، مع توضيحين: **Accounting** يملك كتابة `SalesInvoices` وتخصيصاتها وإشعاراتها وقيودها (لا المدفوعات ذاتها)، و‏**Inventory** يملك سجل حركات التكلفة (حقائق) بينما اختيار تفسيرها (FIFO/متوسط) استراتيجية Accounting‑informing [قرار O13] لا تغيير في السجل. بقية الجدول والقواعد كما هي دون اختصار.

## II.3 Revised Entity Catalog (additions/changes only; all Step 2B entities retained)

- **AR/AP (C‑06):** ‏`SalesInvoices`(+Lines) [NEW]، ‏`SalesAllocations` (SalesInvoiceId، PaymentTransactionId، مبلغ) و`SupplierAllocations` (SupplierInvoiceId، `SupplierPaymentId`، مبلغ) — **جدولان منفصلان** لا جدول عام؛ ‏`SupplierAllocations` لا تشير أبدًا إلى `PaymentTransactions` الخاصة بمدفوعات العملاء، بل إلى سجل مدفوعات موردين مستقل ‏`SupplierPayments` [NEW بأدنى حد: مورد/مبلغ/تاريخ/طريقة/مرجع بنكي]. مصدر حقيقة سداد الموردين = ‏`SupplierPayments` + تخصيصاتها داخل AP الفرعي، منفصلة بنيويًا عن مدفوعات العملاء الواردة. لكل جدول قيد فريد داخل جدوله (عميل: ‏`UQ(PaymentTransactionId, SalesInvoiceId)`؛ مورد: ‏`UQ(SupplierPaymentId, SupplierInvoiceId)`). ‏`CreditNotes` (InvoiceId اختياري + رصيد دائن حر مُستهلك لاحقًا بتخصيصات) و`DebitNotes` (عميل/مورد بمميز نوع) [NEW]؛ سياسة تطبيقهما ومدد الاحتفاظ مفتوحة ‏]قرار O13/O10[. رصيد أي فاتورة = مبلغها − تخصيصاتها − إشعاراتها الدائنة المطبقة (مشتق، لا عمود قابل للتحرير). **`GRNI`** ليس كيانًا: حساب دفتري يُمدَّن/يُدائن عند الاستلام/فاتورة المورد.
- **Manual sales (قرار مالك 2026-12-11):** فواتير بيع يدوية ينشئها الأدمن مباشرة (بلا POS ولا كاشير): النقدية يجوز إصدارها دون عميل مسجل (اسم عميل اختياري بلقطة ‏`CustomerNameSnapshot`)، والآجلة لا تُصدر إلا بعميل مسجل (`IsCredit=1 ⇒ CustomerId NOT NULL`). تتشارك مع الإلكترونية نفس بنية ‏`SalesInvoices` عبر ‏`SourceType` ‏(OnlineOrder/Manual) و`OrderId` اختياري للmanual؛ التحصيل النقدي أو اللاحق يمرّ بـ`Payments`/`PaymentTransactions` المرتبطة بالفاتورة (`SalesInvoiceId` بدل `OrderId`)، وحركات المخزون والترحيل المحاسبي عبر ‏`JournalSourceEvents` كأي بيع إلكتروني — بلا كيانات POS وبلا تكرار.
- **Cost ledger (C‑03):** ‏`InventoryCostMovements` [NEW] سجل حقائق ملحق مستقل: الحركات الواردة بتكلفة المصدر الفعلية (من الاستلام/فاتورة المورد)، والحركات الصادرة بالكمية والمرجع فقط. تكلفة الصرف المحسوبة (UnitCost/TotalCost على الصادر) ناتج استراتيجية وليست حقيقة مستقلة — يجب أن تكون قابلة لإعادة الاشتقاق من هذا السجل + الاستراتيجية المختارة، وأي لقطة مخزنة منها للتدقيق لا تُنشئ مصدر حقيقة موازيًا. يكتب بواسطة Inventory فقط ولا تعيد كتابته أي استراتيجية. بديلا التفسير فوقه: طبقات FIFO ‏(`InventoryValuationLayers`) أو أرصدة متوسط ‏(`InventoryCostBalances`) — **بديلان تطبيقيان لطبقة تفسير واحدة، لا يجتمعان**.
- **Returns (C‑04):** ‏`ReturnAuthorizations` (طلب عميل → طلب/شحنة أصل، سبب)، ‏`ReturnReceipts` (استلام فعلي بالمستودع)، ‏`ReturnInspections` (سطر: Disposition = Restock/Quarantine/Scrap/Reject [سياسة O8]) — كيانات جديدة مبررة بالفصل الفيزيائي، لا زخرفية.
- **Posting registry (C‑01):** ‏`JournalSourceEvents` سجل معالجة بهوية الحدث الخماسية (§II.5) وفريد دائم.
- **Discounts (C‑06):** ‏`DiscountUsages` هو الحقيقة؛ عداد `Discounts` الحالي (إن بقي) Cache يُشتق/يُطابَق ولا يُحرَّر مستقلًا. **حجوزات (C‑06):** صفوف `InventoryReservations` هي الحقيقة للكمية المحجوزة، وعمود `Reserved` التجميعي Cache يُصان شرطيًا داخل نفس الـTx ويُطابَق دوريًا.

## II.4 Updated Relationships and Constraints

- تفردات Step 2B ‏(§I.5) كاملة، مضافًا: ‏`UQ` التخصيصين أعلاه، ‏`UQ(PaymentId, AttemptNo)`، ‏`UQ(ProviderId, ProviderTxRef)` حيث لا يُفرغ، فريد دائم لهوية حدث الترحيل (§II.5)، فريد مشروط لحركة تحصيل COD واحدة ناجحة لكل Payment.
- فهارس: ‏Journals(PeriodId, SourceType, SourceId, CorrelationId)، ‏Allocations(InvoiceId)، ‏Outbox(Status, NextRetryAt)، ‏AuditLogs(EntityType, EntityId, OccurredAt)، ‏Orders(CustomerId, Status, CreatedAt) — مقترحة للتفصيل لا ادعاء وجود.
- تزامن: ‏RowVersion على Periods (منع سباق إغلاق/ترحيل: تحقق Open داخل Tx الترحيل بتحديث شرطي)، Customers، Accounts، مسودات القيود.
- حذف: Restrict افتراضيًا؛ دمج عملاء **ممنوع في التصميم الأول** لحين سياسة معتمدة (C‑06).

## II.5 Posting Engine Design (C‑01)

- **هوية الحدث الخماسية الدائمة:** ‏`JournalSourceEvents` هو سجل/صندوق ورود الترحيل — يسجل هوية الحدث ومتابعة معالجته (حالة/محاولات/مرجع القيد الناتج) وهو **موضع التفرد الوحيد**؛ و`JournalEntries` هو القيد المحاسبي الناتج نفسه ويحمل ‏`SourceEventId` مفتاحًا خارجيًا إلى صف سجله. لا قيد بلا حدث مصدر مسجل، ولا سجلان مستقلان للحقيقة ولا قاعدتا تفرد متعارضتان. الهوية ‏`(SourceType, SourceId, EventType, PostingRuleCode, SequenceNo)` فريدة **بلا استثناء ومدى الحياة** في السجل، حتى بعد عكس القيد الأصلي.
- **القيد**: حدث مستقل بهوية ‏`(REVERSAL, OriginalJournalId, REVERSAL, REVERSAL_RULE, 1)` ومرجع صريح ‏`ReversalOfJournalId`، يُرحَّل في فترة مفتوحة حالية.
- **منع إعادة الترحيل:** إعادة تسليم حدث أصلي معكوس تعيد القيد الأصلي الموجود (حتى لو معكوسًا) كـno‑op؛ أي تصحيح لاحق يتطلب حدث مصدر جديدًا بهوية جديدة من مالكه.
- **إعادة المحاولة:** مستهلك Outbox بمطالبة/تأجير؛ الترحيل + تأكيد الاستهلاك في Tx واحدة؛ تصادم الفريد = استرجاع الموجود وتأكيد بلا إنشاء.
- **تعدد صحيح:** أحداث مختلفة (‏Capture/Settlement/COGS/RefundReversal) أو ‏SequenceNo مختلف (استلامات جزئية) تنتج قيودًا متعددة مشروعة لكل مصدر مجمّع.

## II.6 Payment Lifecycle Design (C‑02)

ثلاثة محاور (كما في Step 2B §I.8) مع حسم مصدر الحقيقة:

| السطح | المصدر | القاعدة |
|---|---|---|
| `PaymentTransactions` | **سجل الحركات المالية الفعلية — مصدر الحقيقة الوحيد لحركة الأموال** | ملحق لا يُعدَّل؛ كل انتقال حالة دفع ذي أثر مالي يقترن بحركة فيه داخل نفس الـTx |
| `Payments` | تجميعة الدفع وحالتها المشتقة | الحالة تُشتق/تُصان من حركاتها داخل Tx الحركة فقط؛ ليست حقيقة مستقلة ولا تُحرَّر مباشرة — فلا حالتان مستقلتان قابلتان للتعارض |
| `Orders.PaymentStatus` | **عرض مشتق** (أو Cache غير authoritative يُحدَّث داخل Tx الدفع فقط) | ممنوع من أي كتابة إدارية مباشرة؛ أي تعديل إداري على الدفع يتم كفعل (تحصيل/اعتماد/استرداد) يكتب حركة |

- اشتقاق Paid لكل طريقة: ‏COD بحركة ‏COD_COLLECTED؛ يدوي بـCapture بعد اعتماد الإثبات (الاعتماد وحده لا يكفي)؛ إلكتروني بـCapture (+علم Settlement منفصل إن اشترط قرار لاحق). **الدفع الجزئي يبقى مفتوحًا (O4)، وتعريف Settlement سؤال فرعي مفتوح غير محسوم** (O3 تخص الأولوية فقط) فلا يُعرَّف Paid بهما الآن.
- فحص مطابقة دوري: العرض المشتق مقابل السجل؛ أي اختلاف يُصلح العرض فقط ويُسجَّل كحدث تدقيق.

## II.7 Inventory Valuation Design (C‑03)

**الفصل البنيوي:** سجل التكلفة (حقائق كمية/قيمة عند الحدث) مستقل تمامًا؛ الاستراتيجية طبقة تفسير فوقه تستهلكه ولا تعيد كتابته. عند الصرف تنشأ ‏COGS من تفسير الاستراتيجية مرجعًا لحركات المصدر؛ وعند المرتجع المقبول الذي اجتاز الفحص وأُعيد فعليًا إلى المخزون بنتيجة Restock يعكس التفسير أصل التكلفة (بطبقة FIFO الأصلية أو بمتوسط O13)، ولا يُفترض أي عكس أو معالجة محاسبية موحدة لنتائج Quarantine أو Scrap أو Reject — معالجتها المحاسبية تبقى مفتوحة ضمن O8/O13؛ وفروق الجرد حركات سالبة/موجبة بقيمة الاستراتيجية الحالية مع حدث فروق محاسبي [مسميات حسابات O13]. المقارنة البنيوية (FIFO طبقات أدق أعلى كلفة بيانات / متوسط أبسط أضعف تتبعًا) معروضة في Step 2C ومحفوظة هنا — **دون اختيار أي منهما**. لقطات تكلفة الصرف المستخدمة في القيود المحاسبية والتدقيق تحتفظ بقيمتها التاريخية ولا تُعدَّل بأثر رجعي، وهي ليست مصدر حقيقة تقييم ثانٍ يتعارض مع FIFO أو المتوسط — عند اكتشاف اختلاف يُعاد الاشتقاق وفق سجل الحركات واستراتيجية التقييم المعتمدة، وتُعالج الفروق بتسوية أو قيد تصحيحي موثق دون تغيير السجل التاريخي أو اللقطة الأصلية.

## II.8 Cross-Module Guards Matrix

آلات Step 2B §I.6 قائمة كما هي؛ الحراسات العابرة التالية تحكم انتقالاتها مجتمعة:

| الانتقال | يُسمح عند | يُمنع عند | علم القرار |
|---|---|---|---|
| Order → Confirmed | حجز مخزون + استهلاك خصم في نفس الـTx | نفاد/استهلاك مكرر | — |
| Payment → Paid | اشتقاق الطريقة في §II.6 (COD_COLLECTED / Capture بعد اعتماد) | إثبات وحده، أو كتابة يدوية على العرض | الجزئي: O4؛ تعريف Settlement سؤال فرعي مفتوح (غير منسوب إلى O3) |
| Shipment → HandedOver | وفق قاعدة الطريقة في §II.6 | دفع إلكتروني غير ملتقَط حيث يشترط القرار ذلك | قرار تسلسل دفع/شحن مفتوح (O3 للأولوية فقط) |
| Shipment → Cancelled | قبل التسليم: إلغاء صرف؛ أثناء النقل: بدء عودة فيزيائية (§II.9) | إلغاء نقري لمخزون غادر بلا عودة فعلية وفحص | O8 |
| Refund → Completed | مرتجع مستلم مفحوص + اعتماد؛ بحركة عكسية وقيد عكسي | حالة طلب لا تسمح بالنشأة | O7/O8 |
| Inventory Convert/Return | صرف عند الشحن؛ عودة فقط عند Received+Restock | عودة مخزون عند نقرة إلغاء | O8 |
| Journal → Posted | متوازن + فترة Open (تحقق داخل Tx) | فترة مغلقة أو هوية مكررة | O13 |
| Journal → Reversed | قيد عكسي مستقل في فترة حالية مفتوحة | تعديل مرحّل أو عكس داخل فترة مغلقة | O13 |

الحارس التاريخي ‏`Paid ⇒ Delivered` في الكود الحالي صالح لـCOD ويُلغى تصميميًا للمدفوع مسبقًا عند PH06/PH07 (لا حذف الآن).

## II.9 Updated Cross-Module Workflows

سير Step 2B التسعة كما هي، مع إحلال ما يلي:

- **شحن/إرجاع (C‑04):** مساران مستقلان لا تسلسل واحد: **(أ) ‏CancelBeforeHandover** — قبل تسليم الشحنة للناقل: إلغاء مستقل بلا عودة فيزيائية (عكس صرف إن وقع، بلا استلام مستودع)؛ **(ب) ‏InTransitReturn** — يبدأ فقط بعد تسليم الشحنة للناقل، ثم ‏ReceivedBack (استلام فعلي بالمستودع)، ثم Inspected (Restock/Quarantine/Scrap/Reject). الاستلام الفعلي لا يعني تلقائيًا إعادة المنتج إلى المخزون المتاح — نتيجة الفحص وحدها تحدد Restock أو Quarantine أو Scrap أو Reject، ولا يعود أي منتج للمخزون المتاح إلا بنتيجة Restock صريحة؛ ولا يُفترض عكس COGS تلقائيًا عند كل استلام مرتجع، بل تبقى المعالجة المحاسبية لكل نتيجة وسياسات الأهلية/النوافذ المرتبطة بها مفتوحة ضمن O8/O13 ولا تنشأ إلا عند حدث الفحص/القرار الموثق لا عند الاستلام وحده.
- **إلكتروني/يدوي/COD:** ‏§II.6 (محاور + Paid مشتقة + تحصيل وحيد).
- **ترحيل:** ‏§II.5 + بروتوكول §II.10.
- **تخصيص مستودع:** خطوة Allocation قبل الحجز (اختيار المستودع سياسة PH05 مفتوحة — سؤال 2C‑09 أُبقي مفتوحًا هنا).

## II.10 Inbox/Outbox Protocol (C‑05)

1. **تحقق أولًا:** توقيع الوارد يُتحقق من الجسم الخام قبل أي حفظ موثوق أو معالجة؛ المرفوض لا يغيّر أي حالة (تسجيل أمني فقط).
2. **ثم Inbox:** حفظ بـ(`ProviderId, ProviderEventId` فريد) + ‏PayloadHash؛ تكرار بنفس البصمة = no‑op؛ **تكرار المعرّف ببصمة مختلفة = Conflict/Quarantine** بلا معالجة ثانية وبلا استبدال الأصل، مع تنبيه.
3. **الترتيب:** ‏SequenceNo لكل تجميعة؛ حدث مستقبلي بفجوة = Parked حتى اكتمال التسلسل أو تصعيد بمهلة [سياسة O9].
4. **إعادة/موت:** تأجير (lease) منتهٍ يُستأنف، عداد محاولات + backoff، Dead‑Letter مرئي بعد السقف؛ الاستهلاك المحاسبي محمي بفريد §II.5.
5. **إثباتات يدوية:** حفظ مقيد الوصول واحتفاظ ADR‑O10 ‏[قرار].

## II.11 Migration Dependencies

كما في Step 2B §I.8 مع تصحيح العرض: ‏PH01 ← {PH02, PH04, PH05} تفرعًا، ثم PH06 (نواة بعد PH01، جزئيات PH03/PH05)، PH07+PH10 قبل PH11، إلخ وفق جدول Master §5 حرفيًا. لا افتراض لأي تطبيق حي.

## II.12 Updated Open Decisions Register

كل قرارات Step 2B §I.9 باقية دون حذف ودون حسم: ADR-O1 بوابة دفع أولى (تنفيذ PH07)، ADR-O2 ناقل أول (تنفيذ PH08)، ADR-O3 أولوية مزودين (PH07)، ADR-O4 دفع جزئي (إغلاق تصميم حالة أموال PH07)، ADR-O5 تسعير شحن (تنفيذ PH08)، ADR-O6 ضرائب/فوترة (ترحيل PH11)، ADR-O7 حالات طلب نهائية (تصميم PH00/تنفيذ PH06)، ADR-O8 استرداد/إلغاء (PH07/PH08)، ADR-O9 إعادة Webhook وترتيبها (تفصيل PH07)، ADR-O10 احتفاظ/PII (إغلاق PH03 وPH13)، ADR-O11 ‏collation (إغلاق تصميم PH01)، ADR-O12 عمر عرض الشحن (PH08)، ADR-O13 سياسات محاسبة/تقييم/فترات (تنفيذ PH11)، ADR-O14 ‏lockout-DoS (تحسين PH02)، ADR-O15 قنوات إشعار (PH13)، ADR-O16 عملة (إغلاق تصميم PH01)، ADR-O17 مصادقة عميل (إغلاق تصميم PH03)، ADR-O18 وسائط/CDN (PH14/PH15)، ADR-O19 مفتاح RequestHash (تنفيذ تحسين PH06 فقط). أسئلة فرعية تحت IDs قائمة: توقيت فاتورة المبيعات/طريقة التخصيص/تطبيق الإشعارات (O4/O13)، تعريف Settlement (سؤال فرعي مفتوح؛ O3 للأولوية وO4 للجزئي فقط)، قاعدة تخصيص المستودع (PH05)، سياسة دمج العملاء والاحتفاظ (O10/PH03)، حدود إعادة المحاولة ومهل الترتيب (O9). لا قرار حُسم في هذه النسخة؛ لاحقًا حُسم O11 (بما فيه قرار D9 المعماري بتاريخ 2026-12-12) وO16 في Master §8.1.

## II.13 C‑01…C‑06 Closure Matrix

| التصحيح | أين دُمج | الحالة الزائلة |
|---|---|---|
| C‑01 | §II.5 هوية دائمة + عكس مستقل | مدمج (بانتظار اعتمادك للنسخة) |
| C‑02 | §II.6 مصدر حقيقة دفع وحيد وحظر كتابة مباشرة | مدمج؛ Settlement/جزئي مفتوحان |
| C‑03 | §II.7 فصل سجل/استراتيجية | مدمج؛ الطريقة O13 |
| C‑04 | §II.3 كيانات مرتجع + §II.9 دورة مفصولة | مدمج؛ أهلية/نتائج O8 |
| C‑05 | §II.10 توقيع/تعارض/ترتيب/تأجير | مدمج؛ حدود O9 |
| C‑06 | §II.3/§II.4 تخصيصات منفصلة + مصادر حقيقة الخصم/الحجز + منع دمج | مدمج؛ فاتورة ضيف O17 وسياسة Credit O13 |

## II.14 Remaining Risks and PH00 Acceptance Checklist

**المخاطر المتبقية:** اعتماد أي تفصيل قبل حسم سياسات O13/O4/O7 قد يقلب حقولًا لاحقًا (يُخفَّف بوسم كل حقل متأثر)؛ وغياب قاعدة اشتقاق Paid النهائية (O3/O4) يمنع تجميد حالة الدفع؛ وبقاء الحالة الحية مجهولة حتى فحص مصرح به. **قائمة القبول:** ☑ حدود/كيانات/علاقات/قيود/آلات/سير/قرارات مفتوحة (هذه النسخة)؛ ☐ اعتمادك لهذه النسخة المنقحة؛ ☐ إلحاق التفصيل بـ`BACKEND_DATA_MODEL.md` (Step 3 بتصريح جديد)؛ ☐ قيد تجميدك في Master §12.

**الحُكم:** هذه النسخة المنقحة هي أساس المراجعة والاعتماد اللاحق — وليست اعتمادًا نهائيًا تلقائيًا بذاتها. بعد اعتمادك إياها تصبح صالحة أساسًا لتفصيل نموذج البيانات في Step 3.

---

*End of document. Created Step 2D (2026-12-10) as a new PH00 design
reference; it modifies no other file and decides no open policy.*
