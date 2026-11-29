<#
 Decodes the jwt= value of a JaaS meeting URL and checks the claims that most often cause
 "Authentication failed". It prints only the header and payload (no signature, no secrets).
 Usage:  .\decode-jwt.ps1 -Url "https://8x8.vc/vpaas-magic-cookie-xxx/nibras-xxx?jwt=eyJ..."
#>
param([Parameter(Mandatory = $true)][string]$Url)

function Decode-Part([string]$s) {
  $s = $s.Replace('-', '+').Replace('_', '/')
  switch ($s.Length % 4) { 2 { $s += '==' } 3 { $s += '=' } }
  [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($s)) | ConvertFrom-Json
}

$uri = [Uri]$Url
$q = [Web.HttpUtility]::ParseQueryString($uri.Query)
$jwt = $q['jwt']
if (-not $jwt) { Write-Host "No jwt= parameter in the URL." -ForegroundColor Red; exit 1 }
$parts = $jwt.Split('.')
if ($parts.Count -ne 3) { Write-Host "The token must have 3 parts." -ForegroundColor Red; exit 1 }

$h = Decode-Part $parts[0]; $p = Decode-Part $parts[1]
$segs = $uri.AbsolutePath.Trim('/').Split('/')
$urlApp = $segs[0]; $urlRoom = $segs[$segs.Count - 1]
$epoch = [DateTime]'1970-01-01T00:00:00Z'
$now = [DateTime]::UtcNow
function T($n) { if ($null -eq $n) { 'missing' } else { $epoch.AddSeconds([double]$n).ToString('u') } }

Write-Host "--- header ---"; Write-Host ("alg={0} typ={1} kid={2}" -f $h.alg, $h.typ, $h.kid)
Write-Host "--- payload ---"
Write-Host ("iss={0} aud={1} sub={2} room={3}" -f $p.iss, $p.aud, $p.sub, $p.room)
Write-Host ("nbf={0}  exp={1}  now={2}" -f (T $p.nbf), (T $p.exp), $now.ToString('u'))
Write-Host ("user.moderator={0}" -f $p.context.user.moderator)

$bad = @()
if ($h.alg -ne 'RS256') { $bad += "alg must be RS256 for JaaS (got $($h.alg))" }
if (-not $h.kid -or -not $h.kid.StartsWith($urlApp + '/')) { $bad += "kid must start with '$urlApp/' (got '$($h.kid)')" }
if ($p.sub -ne $urlApp) { $bad += "sub must equal the AppID in the URL ($urlApp)" }
if ($p.aud -ne 'jitsi') { $bad += "aud must be 'jitsi'" }
if ($p.iss -ne 'chat') { $bad += "iss must be 'chat'" }
if ($p.room -ne '*' -and $p.room -ne $urlRoom) { $bad += "room claim '$($p.room)' does not match the URL room '$urlRoom'" }
if ($p.nbf -and $epoch.AddSeconds([double]$p.nbf) -gt $now) { $bad += "nbf is in the future (server clock ahead?)" }
if ($p.exp -and $epoch.AddSeconds([double]$p.exp) -lt $now) { $bad += "token already expired" }

if ($bad.Count -eq 0) {
  Write-Host "`nClaims look correct. If it still fails, the private key does not match key '$($h.kid)': create a new API key and use set-jaas-key.ps1." -ForegroundColor Green
} else { Write-Host ""; $bad | ForEach-Object { Write-Host ("PROBLEM: " + $_) -ForegroundColor Red } }
