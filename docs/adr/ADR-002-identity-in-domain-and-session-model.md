# ADR-002: كيانات Identity في Domain ونموذج الجلسات

- **الحالة:** مقبول للمراجعة
- **القرار 1 — Identity:** `AppUser : IdentityUser<Guid>` في Domain، ويستخدم Application `UserManager<AppUser>` مباشرة
  (انحراف عملي عن النقاء الصارم لـ Clean Architecture لتفادي طبقة تجريد كاملة فوق Identity).
  `IAppDbContext` يكشف `DbSet`s اللازمة وقد يُقلَّص لاحقًا.
- **القرار 2 — المعرّف:** `UserName` = المعرّف المطبّع (بريد صغير أو `+9665XXXXXXXX`)، والتفرد عبر فهرس Identity.
- **القرار 3 — الجلسات:** Access JWT عمره 15 دقيقة (claims: `sub`, `role`, `sid`, `mfa`). Refresh Token عشوائي 32 بايت، يُخزَّن SHA-256 فقط،
  في كوكي `HttpOnly; Secure; SameSite=Strict; Path=/api/v1/auth`. كل تجديد يستهلك الرمز ذريًا (`UPDATE ... WHERE RevokedAtUtc IS NULL`)؛
  فشل الاستهلاك = إعادة استخدام ⇒ إبطال العائلة كلها وتسجيل حدث تدقيق.
- **القرار 4 — المصادقة الثنائية:** أدوار الإدارة تتطلب TOTP عند الدخول، ويحمل الرمز claim `mfa=true`؛ سياسات الإدارة تتحقق منه في الـ API.
- **القرار 5 — OTP:** HMAC-SHA256 بمفتاح خادم مرتبط بـ (المستخدم، الغرض، الرمز)، استهلاك ذري، حد محاولات، فترة تهدئة لإعادة الإرسال.
- **بدائل مرفوضة:** تخزين Refresh Token في localStorage (عرضة لـ XSS)؛ جلسات كوكي خادمية فقط (لا تناسب تطبيقات الجوال لاحقًا).
