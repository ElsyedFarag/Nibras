# دليل النشر (Staging ثم الإنتاج)

حالة هذا الدليل: الملفات (`Dockerfile`, `web/Dockerfile`, `docker-compose.yml`) **لم تُجرَّب بعد** على جهاز حقيقي. جرّبها على Staging أولًا.

## 1) تجهيز Staging على خادم واحد (Docker Compose)
1. خادم Linux عليه Docker، ونطاق فرعي (مثل staging.example.sa) وشهادة HTTPS عبر وكيل أمامي (Caddy أو Traefik أو موازن السحابة). الكوكي `nibras_rt` معرّف `Secure` فلا يعمل بدون HTTPS.
2. `cp env.staging.example .env` ثم املأ الأسرار (`openssl rand -base64 48` لكل سر). لا يُضاف `.env` إلى Git.
3. شهادة تشفير مفاتيح Data Protection: أنشئ `secrets/dp-cert.pfx` بالأمرين الموجودين في `env.staging.example`، واحفظ نسخة منها مع كلمة سرها في خزنة. **فقدان مفاتيح Data Protection = فقدان قراءة العناوين ورموز البدء المشفّرة.**
4. قناة تحقق حقيقية واحدة على الأقل، وإلا يرفض الخادم الإقلاع في Production عمدًا: `SMS_PROVIDER=Taqnyat` (بعد الترخيص) أو `EMAIL_PROVIDER=Smtp`.
5. أول مدير: مرة واحدة فقط أضف `Seed__AdminIdentifier` و`Seed__AdminPassword` إلى بيئة خدمة api، ثم أزلهما بعد أول إقلاع. يطبع السجل مفتاح TOTP مرة واحدة؛ احفظه في تطبيق المصادقة.
6. `docker compose up -d --build` ثم `curl https://staging.example.sa/health` يجب أن يعيد 200.
7. أنشئ الموظفين من `/admin/roles` (حسابات عادية ثم إسناد دور)، ويفعّل كل موظف مصادقته الثنائية من `/two-factor-setup`.

## 2) قبل الإنتاج الحقيقي (ليست كودًا)
- **Gate A**: اعتماد مزود الدفع، ثم مفتاح حي في الخزنة فقط و`Payments__RealPaymentsEnabled=true` بقرار صريح. جدّد مفتاحي Moyasar الحاليين قبل ذلك.
- ترخيص CST لمزود الرسائل واعتماد اسم المرسل.
- مزود بريد بنطاق خاص مع SPF وDKIM بدل Gmail.
- قاعدة بيانات مُدارة (أو SQL Server بنسخ احتياطي مجدول): نسخة يومية على الأقل، واختبر الاستعادة فعليًا مرة قبل الإطلاق.
- نسخ احتياطي لمجلدي `/data/dp-keys` و`/data/private-files` (أو تخزين كائنات خاص بدل المحلي؛ القرار مفتوح في سجل القرارات).
- مراقبة: فحص `/health` كل دقيقة مع تنبيه، وتجميع سجلات الحاويات. أبلِغ عن ظهور `Outbound notification ... failed` المتكرر.
- مراجعة قانونية لنصوص الشروط والخصوصية وإصدارها (الواجهة تُرسل الإصدار "1.0").

## 3) ما يفعله الخادم لحمايتك تلقائيًا في Production
- يرفض الإقلاع ببوابة دفع Fake، أو مرسل OTP/إشعارات وهمي، أو مفتاح دفع حي دون `RealPaymentsEnabled`.
- يرفض الإقلاع بدون شهادة تشفير مفاتيح Data Protection (إلا بـ `DataProtection__AllowUnencryptedKeys=true` عن علم).
- لا تعمل أدوات التطوير (`simulate-paid`, زرع المستخدمين التجريبيين، طباعة OTP).

## 4) مهام CI
`.github/workflows/ci.yml` يبني ويختبر الخادم والواجهة. لم يُشغَّل بعد على GitHub.
