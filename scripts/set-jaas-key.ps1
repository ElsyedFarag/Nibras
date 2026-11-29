<#
 Writes the JaaS settings into a LOCAL secrets.json from the private-key file you downloaded from
 the JaaS console, without the key ever being typed, pasted in chat, or printed to the screen.
 Usage:
   .\set-jaas-key.ps1 -KeyFile "C:\path\to\jaas.pk" -KeyId "vpaas-magic-cookie-xxx/abc123" -SecretsPath "C:\path\to\secrets.json"
 Then upload the file with WebFTP (Upload). Do NOT edit it in the WebFTP editor (it adds a BOM).
 The old file is saved next to it as secrets.json.bak - delete that copy once you are done.
#>
param(
  [Parameter(Mandatory = $true)][string]$KeyFile,
  [Parameter(Mandatory = $true)][string]$KeyId,
  [Parameter(Mandatory = $true)][string]$SecretsPath
)
$ErrorActionPreference = 'Stop'
if ($KeyId -notmatch '^vpaas-magic-cookie-[0-9a-f]+/[0-9a-zA-Z]+$') { throw "KeyId must look like vpaas-magic-cookie-<hex>/<keyid> (the ID column in API keys)." }
$pem = (Get-Content -Raw -Path $KeyFile).Trim()
if ($pem -notmatch '^-----BEGIN (RSA )?PRIVATE KEY-----' -or $pem -notmatch '-----END (RSA )?PRIVATE KEY-----$') { throw "The file is not a PEM private key." }
if ($pem -match 'BEGIN PUBLIC KEY') { throw "That is the PUBLIC key. Use the private key (.pk) file." }
$appId = $KeyId.Split('/')[0]

if (Test-Path $SecretsPath) {
  Copy-Item $SecretsPath "$SecretsPath.bak" -Force
  $cfg = Get-Content -Raw -Path $SecretsPath | ConvertFrom-Json
} else { $cfg = [pscustomobject]@{} }
if (-not $cfg.PSObject.Properties['Meetings']) { $cfg | Add-Member -NotePropertyName Meetings -NotePropertyValue ([pscustomobject]@{}) }
$m = $cfg.Meetings
foreach ($kv in @{ Provider = 'JaaS'; JaasAppId = $appId; JaasKeyId = $KeyId; JaasPrivateKey = ($pem -replace "`r`n", "`n") }.GetEnumerator()) {
  if ($m.PSObject.Properties[$kv.Key]) { $m.($kv.Key) = $kv.Value } else { $m | Add-Member -NotePropertyName $kv.Key -NotePropertyValue $kv.Value }
}
$json = $cfg | ConvertTo-Json -Depth 20
[IO.File]::WriteAllText($SecretsPath, $json, (New-Object Text.UTF8Encoding $false))
Write-Host "Done: Meetings section written to $SecretsPath (key not displayed). Backup: $SecretsPath.bak" -ForegroundColor Green
Write-Host "Next: upload it with WebFTP, restart the site, then try joining a new lesson." -ForegroundColor Yellow
