# النشر على MonsterASP.NET (IIS، بلا Docker)

الموقع يخدم **الواجهة والـ API معًا من نفس الدومين** (`https://nibras-edu.runasp.net`). هذا ضروري لأن كوكي التجديد `SameSite=Strict`.
الحزمة تُبنى بـ `scripts\publish-monsterasp.ps1` وتضع الواجهة في `wwwroot` داخل الـ API.

## 1) قاعدة البيانات
من لوحة MonsterASP ← Databases ← أنشئ قاعدة MSSQL (احفظ الخادم والاسم والمستخدم وكلمة المرور). سلسلة الاتصال تكون بصيغة:
`Server=<الخادم>;Database=<الاسم>;User Id=<المستخدم>;Password=<كلمة المرور>;TrustServerCertificate=True`
(انسخها من اللوحة إن عرضتها جاهزة). القاعدة تبدأ فارغة؛ الهجرة `Init` تُنشئ الجداول عند أول إقلاع.

## 2) ملف الأسرار على الخادم (لا يُرفع مع الحزمة)
انسخ `docs\secrets.monsterasp.example.json` وعبّئ القيم (أسرار جديدة، 48 حرفًا عشوائيًا لكل مفتاح؛ `openssl rand -base64 48` أو مولّد كلمات مرور).
ارفعه **بنفسك** عبر File manager/FTP إلى المسار `App_Data/secrets.json` داخل مجلد الموقع (أنشئ المجلد `App_Data` إن لم يوجد). لا تضعه داخل `wwwroot` ولا ترسله في المحادثة.
- `App_Data` مقطع مخفي في IIS فلا يُخدَّم للمتصفح، ولا تمسحه حزمة النشر.
- `DataProtection:AllowUnencryptedKeys=true`: مفاتيح التشفير تُحفظ في `App_Data/dp-keys` غير مشفّرة، وحمايتها من المنصة (مجلد غير مخدوم). قبول معلوم لهذه المرحلة؛ لا تحذف المجلد أبدًا (فقده = فقد قراءة العناوين المشفّرة).
- الدفع: `RealPaymentsEnabled=false` ومفتاح `sk_test_` فقط. التحقق: الرموز بالبريد عبر Gmail (`Sms:Provider=Fake`)، فيسجّل المستخدمون بالبريد لا بالجوال.
- الاجتماعات: `https://meet.jit.si` للتجربة فقط؛ للإنتاج خادم Jitsi خاص.

## 3) بناء الحزمة (على جهازك)
```
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
.\scripts\publish-monsterasp.ps1
```
الناتج: `publish\nibras-site.zip`.

## 4) الرفع
1. أوقف الموقع مؤقتًا من اللوحة (يتجنب قفل الملفات)، أو ضع ملف `app_offline.htm`.
2. ارفع محتوى الـ zip (بعد فكّه) إلى جذر الموقع (`\wwwroot` في FTP) **فوق** الملفات القديمة. لا تمسح `App_Data`.
3. شغّل الموقع، وافتح `https://nibras-edu.runasp.net/health` فيجب أن يظهر `Healthy`.
4. افتح `https://nibras-edu.runasp.net`، وسجّل الدخول بالمدير (يطبع النظام مفتاح TOTP مرة واحدة في السجل: من اللوحة ← Logs أو ملفات `logs\stdout`؛ فعّل stdout مؤقتًا في `web.config` بـ `stdoutLogEnabled="true"` ثم أعده `false`).

## 5) ميسر
في لوحة ميسر (الوضع التجريبي): Webhook على `https://nibras-edu.runasp.net/api/v1/webhooks/payments/Moyasar` بالسر نفسه الموجود في `secrets.json`. بعد الدفع يعود العميل إلى `/bookings?payment=return`.

## 6) حدود الخطة المجانية (انتبه)
- ذاكرة 256MB وربما يُوقف التطبيق عند الخمول: المهام الخلفية (انتهاء مهلة الدفع/القبول، الإتمام التلقائي) تعمل فقط والتطبيق شغّال. للاعتماد عليها فعليًا تحتاج خطة مدفوعة أو نبضًا خارجيًا (UptimeRobot على `/health` كل 5 دقائق).
- إن ظهر خطأ 500.30 عند الإقلاع: فعّل stdout كما فوق وأرسل لي السطور الأولى (غالبًا مفتاح ناقص أو سلسلة اتصال خاطئة؛ الخادم يرفض الإقلاع عمدًا بإعدادات ناقصة).
- كل هذا غير مجرَّب على MonsterASP فعليًا.

## النشر من Visual Studio (WebDeploy)
1. في لوحة MonsterASP ← Deploy ← Visual Studio access ← **Download publish profile** (ملف `.pubxml`/`.PublishSettings`، يحوي كلمة مرور النشر؛ لا ترسله ولا ترفعه إلى Git).
2. في Visual Studio: انقر يمين على مشروع `Nibras.Api` ← Publish ← Import profile واختر الملف.
3. **مهم جدًا قبل النشر:** Publish ← Show all settings ← File Publish Options ← **ألغِ** خيار «Remove additional files at destination». وإلا مسح النشر مجلد `App_Data` (فيه `secrets.json` ومفاتيح التشفير `dp-keys`) فيضيع.
4. اضغط Publish. المشروع يبني الواجهة تلقائيًا (`npm install` و`npm run build` من مجلد `web`) ويضعها في `wwwroot` الناتج. (يلزم Node على جهازك. لتخطي بناء الواجهة: `-p:SkipSpaBuild=true`.)
5. ملف الأسرار `App_Data/secrets.json` يُرفع **مرة واحدة** بـ WebFTP أو FTP من نفس صفحة Deploy في اللوحة (WebDeploy لا ينقله لأنه ليس جزءًا من المشروع). في FTP جذر الموقع هو `\wwwroot`... تأكد أين يقع `App_Data` بالنسبة لجذر الموقع: يجب أن يكون **بجانب** `Nibras.Api.dll` و`web.config`، لا داخل مجلد فرعي.

## المصادقة الثنائية للمدير (اختيارية) واسترداد القفل
المدير الأولي يُنشأ **بلا** مصادقة ثنائية ولا يُكتب أي مفتاح في السجل. عند أول دخول تظهر له نافذة تدعوه لتفعيلها (باركود + مفتاح يدوي)، ويمكنه التفعيل لاحقًا من «حسابي وأمانه». لجعلها **إلزامية** لكل حسابات الإدارة (يُنصح به قبل تفعيل الدفع الحقيقي) أضف في `App_Data/secrets.json`: `"Security": { "RequireStaffTwoFactor": true }`.

إن فعّلتها وضاع تطبيق المصادقة: أضف في `App_Data/secrets.json` داخل قسم `Seed`: `"ResetAdminTwoFactor": true` وأعد تشغيل الموقع. يعطّل الثنائية للمدير فقط. ثم ادخل بكلمة المرور وفعّلها من جديد، **وأزل السطر** من `secrets.json` وأعد التشغيل.
