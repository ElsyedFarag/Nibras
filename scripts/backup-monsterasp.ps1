<#
  نسخة احتياطية لقاعدة بيانات نبراس على MonsterASP/databaseasp.net إلى جهازك (ملف .bacpac مضغوط ومؤرَّخ).
  يعمل على جهازك أنت: لا يُحفظ أي سر. بيانات الاتصال تُدخَل عند التشغيل وكلمة المرور مخفية.
  المتطلب: SqlPackage (يأتي مع Visual Studio أو SSMS، أو: dotnet tool install -g microsoft.sqlpackage).
  التشغيل:  powershell -ExecutionPolicy Bypass -File scripts\backup-monsterasp.ps1
  تنبيه: النسخة تحتوي بيانات شخصية. خزّنها مشفّرة في مكان خاص ولا ترفعها لمستودع ولا تشاركها.
#>
param(
    [string]$OutDir = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'NibrasBackups'),
    [int]$Keep = 14
)
$ErrorActionPreference = 'Stop'

$cmd = Get-Command sqlpackage -ErrorAction SilentlyContinue
$sqlpackage = $null
if ($cmd) { $sqlpackage = $cmd.Source }
if (-not $sqlpackage) {
    $candidates = Get-ChildItem "C:\Program Files*\Microsoft SQL Server\*\DAC\bin\SqlPackage.exe", "C:\Program Files*\Microsoft Visual Studio\*\*\Common7\IDE\Extensions\Microsoft\SQLDB\DAC\SqlPackage.exe" -ErrorAction SilentlyContinue | Sort-Object FullName -Descending
    $sqlpackage = $candidates | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $sqlpackage) { throw "SqlPackage غير موجود. ثبّته: dotnet tool install -g microsoft.sqlpackage" }

$server = Read-Host 'خادم القاعدة (مثل dbXXXX.databaseasp.net)'
$db     = Read-Host 'اسم القاعدة'
$user   = Read-Host 'المستخدم'
$secure = Read-Host 'كلمة المرور' -AsSecureString
$plain  = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$file  = Join-Path $OutDir "nibras-$stamp.bacpac"

try {
    & $sqlpackage /Action:Export /TargetFile:$file /SourceConnectionString:"Server=$server;Database=$db;User ID=$user;Password=$plain;Encrypt=True;TrustServerCertificate=True;Connection Timeout=60"
    if ($LASTEXITCODE -ne 0) { throw "فشل التصدير (الرمز $LASTEXITCODE). لا نسخة صالحة." }
} finally { $plain = $null }

if (-not (Test-Path $file) -or (Get-Item $file).Length -lt 10KB) { throw "الملف الناتج غير موجود أو صغير جدًا؛ اعتبر النسخة فاشلة." }
Compress-Archive -Path $file -DestinationPath "$file.zip" -Force
Remove-Item $file
Write-Host "تمت النسخة: $file.zip ($([math]::Round((Get-Item "$file.zip").Length/1KB)) KB)" -ForegroundColor Green

# الإبقاء على آخر $Keep نسخة فقط
Get-ChildItem $OutDir -Filter 'nibras-*.bacpac.zip' | Sort-Object LastWriteTime -Descending | Select-Object -Skip $Keep | Remove-Item -Force
Write-Host "تذكير: جرّب الاستعادة على قاعدة جديدة مرة شهريًا (docs/BACKUP-AND-MONITORING.md)." -ForegroundColor Yellow
