<#
  يولّد ترحيل EF الأولي (أو ترحيلًا جديدًا) ويعيد بناء قاعدة التطوير به.
  الاستخدام من جذر المشروع:  scripts\make-migration.ps1            # ترحيل Init + إعادة إنشاء قاعدة التطوير
                              scripts\make-migration.ps1 -Name AddX -KeepDatabase   # ترحيل جديد فقط دون مسّ القاعدة
  تحذير: بلا -KeepDatabase يُحذف قاعدة التطوير (بياناتها تُفقد) ويُطلب منك التأكيد.
#>
param(
    [string]$Name = "Init",
    [switch]$KeepDatabase,
    [string]$ConnectionString = "Server=(localdb)\MSSQLLocalDB;Database=Nibras;Trusted_Connection=True;TrustServerCertificate=True"
)
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")

$infra = "src/Nibras.Infrastructure"; $api = "src/Nibras.Api"
$env:ConnectionStrings__Default = $ConnectionString

if (-not (Get-Command dotnet-ef -ErrorAction SilentlyContinue)) {
    Write-Host "تثبيت dotnet-ef (مرة واحدة)..." -ForegroundColor Yellow
    dotnet tool install --global dotnet-ef
}

if (-not $KeepDatabase) {
    $ok = Read-Host "سيُحذف قاعدة التطوير '$ConnectionString' وتُفقد بياناتها. اكتب YES للمتابعة"
    if ($ok -ne "YES") { Write-Host "أُلغي."; exit 1 }
}

Write-Host "توليد الترحيل $Name ..." -ForegroundColor Cyan
dotnet ef migrations add $Name --project $infra --startup-project $api
if ($LASTEXITCODE -ne 0) { throw "فشل توليد الترحيل" }

if (-not $KeepDatabase) {
    dotnet ef database drop --force --project $infra --startup-project $api
    if ($LASTEXITCODE -ne 0) { throw "فشل حذف قاعدة التطوير. أغلق أي تشغيل للمشروع (dev-run أو Visual Studio) ثم أعد المحاولة بـ -Name مختلف أو احذف مجلد Migrations أولًا." }
    Write-Host "تم. شغّل scripts\dev-run.cmd لإنشاء القاعدة بالترحيل، ثم dotnet test للتأكد." -ForegroundColor Green
} else {
    Write-Host "تم توليد الترحيل. يُطبَّق تلقائيًا عند التشغيل التالي." -ForegroundColor Green
}
Write-Host "أضف مجلد $infra/Migrations إلى Git، وراجع docs/MIGRATIONS.md (SchemaPatches يتوقف مع وجود ترحيلات)."
