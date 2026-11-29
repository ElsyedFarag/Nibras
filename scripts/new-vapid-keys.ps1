# يولّد مفاتيح VAPID لإشعارات Web Push ويعرضها على الشاشة فقط (لا يحفظها في ملف ولا يرسلها لأي مكان).
# انسخ القيمتين إلى secrets.json على الخادم (القسم Push) أو إلى متغيرات البيئة Push__PublicKey و Push__PrivateKey.
# المفتاح الخاص سرّي: لا تلصقه في المحادثة ولا في Git.
$ErrorActionPreference = 'Stop'
function ToB64Url([byte[]]$b) { [Convert]::ToBase64String($b).TrimEnd('=').Replace('+', '-').Replace('/', '_') }
$ecdsa = [System.Security.Cryptography.ECDsa]::Create([System.Security.Cryptography.ECCurve]::CreateFromFriendlyName('nistP256'))
$p = $ecdsa.ExportParameters($true)
$pub = New-Object byte[] 65
$pub[0] = 4
[Array]::Copy($p.Q.X, 0, $pub, 1, 32)
[Array]::Copy($p.Q.Y, 0, $pub, 33, 32)
Write-Host ''
Write-Host 'Push:PublicKey  (عام، يُعرض للمتصفح)'
Write-Host (ToB64Url $pub)
Write-Host ''
Write-Host 'Push:PrivateKey (سرّي)'
Write-Host (ToB64Url $p.D)
Write-Host ''
Write-Host 'Push:Subject    (اختياري) مثل: mailto:support@your-domain.sa'
