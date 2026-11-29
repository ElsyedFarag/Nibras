<#
 تشغيل محلي للتطوير على LocalDB (أو أي SQL Server عبر -ConnectionString).
 يولّد أسرارًا عشوائية لهذه الجلسة فقط (لا تُحفظ في أي ملف) ثم يشغّل الواجهة.
 ملاحظة: تغيّر الأسرار في كل تشغيل يُبطل الجلسات القديمة (JWT) وروابط التنزيل الموقّعة؛ لا بأس في التطوير.
 لا تستخدم هذا السكربت للإنتاج: الأسرار هناك من خزنة أسرار.

 مثال:  ./scripts/dev-run.ps1
        ./scripts/dev-run.ps1 -AdminIdentifier admin@example.com -AdminPassword "Str0ng-Passw0rd!"
#>
param(
    [string]$ConnectionString = "Server=(localdb)\MSSQLLocalDB;Database=Nibras;Trusted_Connection=True;TrustServerCertificate=True",
    [string]$AdminIdentifier = "",
    [string]$AdminPassword = "",
    # Fake (افتراضي، بلا شبكة) أو Moyasar (Sandbox فقط عبر مفتاح sk_test_)
    [ValidateSet("Fake", "Moyasar")][string]$PaymentProvider = "Fake",
    # سر الإشعارات: يجب أن يطابق ما تُدخله في لوحة Moyasar. إن تُرك فارغًا مع Moyasar يُطلب إدخاله.
    [string]$WebhookSecret = "",
    # ينشئ طالبًا ومدرسًا تجريبيين معتمدين (Development فقط) لتشغيل sandbox-flow.ps1
    # موظف دعم تجريبي (Development فقط) لشاشة /admin/support؛ يُطبع مفتاح TOTP له مرة واحدة
    [string]$SupportIdentifier = "",
    [string]$SupportPassword = "",
    [switch]$SandboxUsers,
    [string]$SandboxPassword = "Sandbox#Test2026"
)

function New-Secret {
    # يعمل على Windows PowerShell 5.1 (.NET Framework) وPowerShell 7: الدالة الساكنة GetBytes(int) غير موجودة في الأول
    $bytes = New-Object byte[] 48
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
    [Convert]::ToBase64String($bytes)
}

$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ConnectionStrings__Default = $ConnectionString
$env:Jwt__SigningKey = New-Secret
$env:Otp__HmacKey = New-Secret
$env:Storage__UrlSigningKey = New-Secret
# الدفع في التطوير: بوابة Fake فقط (لا مال حقيقي). سر الإشعارات عشوائي لهذه الجلسة.
if ($PaymentProvider -eq "Moyasar") {
    # المفتاح يُدخل مخفيًا ولا يُكتب في أي ملف ولا يظهر في سجل الأوامر
    $secure = Read-Host "Moyasar TEST secret key (sk_test_...)" -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { $key = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
    if (-not $key.StartsWith("sk_test_")) { throw "Only a Moyasar TEST key (sk_test_...) is accepted by this script. Live keys are blocked." }
    if (-not $WebhookSecret) {
        $wsec = Read-Host "Webhook secret (a random token YOU choose; same value as in the Moyasar dashboard; NOT an API key)" -AsSecureString
        $wb = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($wsec)
        try { $WebhookSecret = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($wb) } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($wb) }
    }
    if ($WebhookSecret.Length -lt 16) { throw "Webhook secret must be at least 16 characters." }
    if ($WebhookSecret -match "^(sk|pk)_") { throw "That looks like an API key. The webhook secret must be a separate random token, never an API key." }
    if ($WebhookSecret -eq $key) { throw "The webhook secret must differ from the API key." }
    $env:Payments__Provider = "Moyasar"
    $env:Payments__ApiKey = $key
    $env:Payments__WebhookSecret = $WebhookSecret
} else {
    # الدفع في التطوير: بوابة Fake فقط (لا مال حقيقي). سر الإشعارات عشوائي لهذه الجلسة.
    $env:Payments__Provider = "Fake"
    $env:Payments__WebhookSecret = New-Secret
}

if ($AdminIdentifier -and $AdminPassword) {
    $env:Seed__AdminIdentifier = $AdminIdentifier
    $env:Seed__AdminPassword = $AdminPassword
}

if ($SupportIdentifier -and $SupportPassword) {
    $env:Seed__SupportIdentifier = $SupportIdentifier
    $env:Seed__SupportPassword = $SupportPassword
}

if ($SandboxUsers) {
    # مستخدمان تجريبيان محليان فقط (بيئة Development) لاختبار دورة الدفع؛ كلمة مرور محلية غير سرية.
    $env:Seed__SandboxUsers = "true"
    $env:Seed__SandboxPassword = $SandboxPassword
}

# منافذ ثابتة حتى لا يتغير عنوان الـAPI كل تشغيل (وكيل الواجهة في web يفترض 63304).
# --no-launch-profile يتجاهل launchSettings.json (ذو المنافذ العشوائية)، فنضبط البيئة صراحةً.
$env:ASPNETCORE_ENVIRONMENT = "Development"
$env:ASPNETCORE_URLS = "https://localhost:63304;http://localhost:63305"
dotnet run --project src/Nibras.Api --no-launch-profile
