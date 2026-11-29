# الانتقال إلى ترحيلات EF (Migrations)

## الوضع الحالي
وُلّدت الهجرة الأولى `Init` (2026-11-11) وهي ضمن `src/Nibras.Infrastructure/Migrations`، وتشمل كل المخطط الحالي (الباقات، ملاحظات الدرس، صور الحساب...). أي تغيير مخطط بعدها يكون بهجرة جديدة: `scripts\make-migration.ps1 -Name AddX -KeepDatabase`.
(قاعدة تطوير قديمة أُنشئت بـ `EnsureCreated` تُحذف وتُنشأ من جديد، فهي لا تقبل `MigrateAsync`.)

## كيف يتصرف الكود
- إن وُجدت ترحيلات في `src/Nibras.Infrastructure/Migrations` وكان المزود SQL Server: يُنفَّذ `MigrateAsync` ويتوقف تطبيق `SchemaPatches`.
- لا ترحيلات، أو مزود آخر (SQLite في الاختبارات): `EnsureCreated` كما هو.
- لا يُجمع بين الوضعين على قاعدة واحدة: قاعدة أُنشئت بـ `EnsureCreated` تفشل عند `MigrateAsync` (الجداول موجودة).

## الطريقة المختصرة (سكربت)
```
scripts\make-migration.ps1                          # يولّد Init ويعيد إنشاء قاعدة التطوير (يطلب YES)
scripts\make-migration.ps1 -Name AddX -KeepDatabase  # ترحيل جديد لاحقًا دون مسّ القاعدة
```
ثم `scripts\dev-run.cmd` و`dotnet test`. السكربت غير مجرَّب من جهتي (لا .NET في بيئتي)؛ أرسل لي أي خطأ.

## حماية الإنتاج
في بيئة `Production` على SQL Server يفشل الإقلاع إن لم توجد ترحيلات (لا `EnsureCreated` ولا `SchemaPatches` في الإنتاج).

## قاعدة تطوير (يمكن فقدان بياناتها)
من جذر المشروع، بعد التأكد أن النموذج في شكله النهائي:
```
dotnet tool install --global dotnet-ef        # مرة واحدة
dotnet ef migrations add Init --project src/Nibras.Infrastructure --startup-project src/Nibras.Api
dotnet ef database drop --force --project src/Nibras.Infrastructure --startup-project src/Nibras.Api
scripts\dev-run.ps1
```
التشغيل التالي ينشئ القاعدة بالترحيلات. أضف مجلد `Migrations` إلى Git.

## قاعدة فيها بيانات يجب إبقاؤها (baseline)
1. ولّد `Init` كما فوق، ثم ولّد سكربت: `dotnet ef migrations script --idempotent -o init.sql ...`.
2. لا تشغّل `init.sql` كاملًا على قاعدة موجودة. أدخل فقط سجل الترحيلات الأولى ليعتبرها EF مطبّقة:
```
IF OBJECT_ID('[__EFMigrationsHistory]') IS NULL
  CREATE TABLE [__EFMigrationsHistory] (MigrationId nvarchar(150) NOT NULL PRIMARY KEY, ProductVersion nvarchar(32) NOT NULL);
INSERT INTO [__EFMigrationsHistory] VALUES ('<اسم ملف Init بالطابع الزمني>', '10.0.0');
```
3. تأكد أن مخطط القاعدة مطابق للنموذج (طُبّقت كل بنود `SchemaPatches`) قبل الخطوة 2.

## بعد الانتقال
- كل تغيير نموذج: `dotnet ef migrations add <Name> ...` ثم يُطبَّق تلقائيًا عند التشغيل، أو يُنشأ سكربت للإنتاج (`migrations script --idempotent`).
- احذف `SchemaPatches.cs` وسطر استدعائه عند اعتماد الترحيلات في كل البيئات.
- في الإنتاج راجع السكربت قبل تطبيقه ولا تعتمد على التطبيق التلقائي بلا نسخة احتياطية.
