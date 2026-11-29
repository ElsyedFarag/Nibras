# الدفع: تشغيل Sandbox وحالة التحقق من Moyasar

## ما تحققتُ منه من الوثائق العامة (docs.moyasar.com، قُرئت أثناء التطوير)
- المصادقة: HTTP Basic، المفتاح السري اسم مستخدم وكلمة مرور فارغة؛ الأساس `https://api.moyasar.com/v1`؛ مفاتيح تجريبية `sk_test_` وحية `sk_live_`.
- `POST /invoices`: `amount` عدد صحيح بأصغر وحدة (الحد الأدنى 100)، `currency`، `description`، `success_url`، `back_url`، `expired_at`؛ يعيد `id` و`url`.
- `GET /payments/:id`، `GET /payments` (`created[gt]`, `created[lt]`, `page`، والرد `payments` و`meta`)، حقول الدفعة: `id, status, amount, refunded, fee, currency, invoice_id, created_at`.
- `POST /payments/:id/refund` بـ`amount` اختياري (كامل أو جزئي)، للدفعات «captured» فقط.
- الحالات: initiated, paid, failed, authorized, captured, refunded, voided, verified (وexpired في التصفية).
- الإشعارات: لا توقيع في ترويسة. الحقل `secret_token` داخل الجسم يُقارَن بسر تضبطه في لوحة Moyasar. الحقول: `id, type, created_at, secret_token, account_name, live, data`. الأنواع: `payment_paid, payment_faild` (بهذا الإملاء)، `payment_refunded, payment_voided, payment_authorized, payment_captured, payment_verified`. على المستقبِل إعادة 2xx بسرعة؛ تعاد المحاولة 5 مرات (فورًا، 1د، 10د، 30د، ساعة، ساعتان).
- Idempotency موثقة لإنشاء الدفعة فقط (`given_id` في الجسم)، ولا ذكر لها للاسترداد أو الفواتير.
- منتجات المنصات: تقسيم المدفوعات عند الدفع ومدفوعات للبائعين (Moyasar Payout) كإضافة، **بتفعيل تجاري عبر فريق المبيعات** ولم تُذكر الرسوم ولا مدد التسوية.

## ما لم أستطع التحقق منه (لا تفترض دعمه)
1. قبول نشاط نبراس ونموذجها التجاري (وساطة) من Moyasar.
2. مدى وApple Pay على الفاتورة المستضافة لحساب نبراس.
3. تفعيل Split/Marketplace/Payout لحساب نبراس وشروطه وتكلفته.
4. الرسوم ومدة التسوية ورسوم الاسترداد.
5. متطلبات التسجيل والترخيص (مثل ترخيص البنك المركزي السعودي لنموذج الوساطة، يلزم استشارة قانونية).
6. أن `metadata` مقبولة عند إنشاء الفاتورة (تظهر في الرد فقط في الوثيقة) — لذلك لا نرسلها ونربط بـ`invoice_id`.
7. صيغة طوابع `created[gt]/[lt]` الدقيقة، وما إذا كانت `paid` قابلة للاسترداد مثل `captured`.
8. سلوك الرد على الاسترداد المتكرر.
**لم يُشغَّل المحوّل مقابل Sandbox حقيقي.** اختباراته تتحقق من فهمنا للوثائق عبر خادم وهمي فقط.

## تشغيل محلي بلا مال حقيقي (الافتراضي)
`scripts\dev-run.cmd` يضبط `Payments__Provider=Fake` وسر إشعارات عشوائي. بوابة Fake لا تُقبل في Production (يرفض Program.cs الإقلاع).

## تجربة Moyasar Sandbox (بعد فتح حساب تجريبي)
متغيرات البيئة (لا تضعها في ملفات المستودع):
```
Payments__Provider=Moyasar
Payments__ApiKey=sk_test_...            # المفتاح السري التجريبي
Payments__WebhookSecret=<سر عشوائي 16+ حرفًا تدخله أيضًا في لوحة Moyasar>
Payments__SuccessUrl=https://<واجهتك>/bookings?payment=return
Payments__BackUrl=https://<واجهتك>/bookings?payment=cancelled
```
في لوحة Moyasar (وضع تجريبي): أضف Webhook على `https://<عنوان عام>/api/v1/webhooks/payments/Moyasar` بالـSecret نفسه وأحداث الدفع. للتجربة المحلية استخدم نفقًا عامًا (HTTPS إلزامي). ثم: سجّل مدرسًا وحجزًا وقبولًا، `POST /api/v1/bookings/{id}/payments` بترويسة `Idempotency-Key`، افتح `checkoutUrl`، وادفع ببطاقة تجريبية من وثائق Moyasar.

## نتائج تجربة Sandbox الفعلية (28–29 أكتوبر 2026، أجراها المطوّر على LocalDB وحساب TEST)

تحقق عمليًا (حساب اختبار، بلا مال حقيقي):
- إنشاء فاتورة `POST /invoices` بمبلغ 100.00 SAR ناجح ويعيد رابط دفع مستضاف.
- الدفع ببطاقة اختبار (Visa `4111111111111111`) نجح، والمزامنة اليدوية (`/payments/{id}/sync`) حوّلت الدفعة إلى `Succeeded` وسجّلت وقت الدفع.
- إلغاء متأخر (أقل من 6 ساعات): لا استرداد، وسُجّلت عمولة `LateCancellation` (100 / عمولة 15 / مدرس 85).
- إلغاء قبل أكثر من 24 ساعة: استرداد كامل نفّذه المزود، وانتهت الدفعة بحالة `Refunded` بمبلغ مسترد 100.00. أي أن استرداد دفعة `paid` مقبول في Sandbox.

- Webhook حقيقي من Moyasar عبر نفق Cloudflare: وصل `payment_paid` للدفعتين (نتيجة المعالجة `Succeeded`) و`payment_refunded` للاسترداد (نتيجة `NoChange` لأن الاسترداد كان قد اكتمل عبر مسارنا)، وسجّلت لوحة Moyasar محاولات بحالة SUCCESS من أول إرسال، ولا تكرار في `PaymentWebhookEvents`.

لم يُتحقق منه بعد في هذه التجربة (لا تفترضه):
- إتمام دفع فعلي بـ mada أو Apple Pay (أفاد المطوّر بظهورهما في صفحة الدفع المستضافة فقط؛ لم تُجرَّب عملية دفع بهما، وApple Pay قد يحتاج إعدادًا إضافيًا في الحساب الحي).
- المسار الحي (Live): لم يُجرَّب ولا يجوز قبل قرارات البوابة A.

## ضوابط منع المال الحقيقي
- `Payments:Provider` الافتراضي `Fake`.
- مفتاح `sk_live_` يُرفض عند الإقلاع ما لم `Payments__RealPaymentsEnabled=true`، وهو false افتراضيًا ويُبقى كذلك حتى تُستوفى البنود أعلاه وقرارات Gate A.
- إشعار حي (`live=true`) يُرفض مع مفتاح تجريبي والعكس.

## نقاط API
- طالب/ولي أمر: `POST /api/v1/bookings/{id}/payments`، `GET /api/v1/payments/{id}`، `POST /api/v1/payments/{id}/sync`.
- مزود: `POST /api/v1/webhooks/payments/{provider}` (مجهول، يُصادَق بالسر).
- مدرس: `GET /api/v1/teacher/earnings`.
- مالية/مدير (MFA): `/api/v1/admin/payments`، `/refunds` وإنشاء واعتماد ورفض الاسترداد، `/commission-rules`، `/financial-report`، `/payouts` وتوليدها وانتقالاتها، `/reconciliation`.
