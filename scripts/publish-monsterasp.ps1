# يبني الواجهة والـ API ويجمعهما في حزمة واحدة جاهزة للرفع على MonsterASP (IIS): publish\nibras-site.zip
# الاستعمال من جذر المشروع:  .\scripts\publish-monsterasp.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root "publish\site"
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

Write-Host "1) بناء الواجهة ..."
Push-Location (Join-Path $root "web")
npm install
if ($LASTEXITCODE -ne 0) { throw "فشل npm install" }
npm run build
if ($LASTEXITCODE -ne 0) { throw "فشل بناء الواجهة" }
Pop-Location

Write-Host "2) نشر الـ API ..."
dotnet publish (Join-Path $root "src\Nibras.Api\Nibras.Api.csproj") -c Release -o $out
if ($LASTEXITCODE -ne 0) { throw "فشل dotnet publish" }

Write-Host "3) نسخ الواجهة إلى wwwroot ..."
$www = Join-Path $out "wwwroot"
if (Test-Path $www) { Remove-Item $www -Recurse -Force }
Copy-Item (Join-Path $root "web\dist") $www -Recurse

# لا نشحن أسرارًا ولا مفاتيح: App_Data على الخادم فقط
foreach ($n in @("App_Data", "appsettings.Development.json")) {
    $p = Join-Path $out $n
    if (Test-Path $p) { Remove-Item $p -Recurse -Force }
}

$zip = Join-Path $root "publish\nibras-site.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path (Join-Path $out "*") -DestinationPath $zip
Write-Host "تم: $zip"
Write-Host "ارفع محتواه إلى wwwroot الموقع على MonsterASP (انظر docs\DEPLOY-MONSTERASP.md). لا ترفع/تمسح App_Data على الخادم."
