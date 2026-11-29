# see docs/payments-moyasar.md
# see docs/payments-moyasar.md
# see docs/payments-moyasar.md
param(
    [string]$BaseUrl = "http://localhost:58495",
    [string]$Password = "Sandbox#Test2026",
    [string]$PaymentId = "",
    # index of the slot to book (0 = earliest). Use ~12 to get a slot more than 24h away (full refund on cancel).
    [int]$SlotIndex = 0,
    # cancel this booking as the student and show the refund result
    [string]$CancelBookingId = ""
)
$ErrorActionPreference = "Stop"
$api = "$BaseUrl/api/v1"

function Login($id) {
    $r = Invoke-RestMethod -Method Post -Uri "$api/auth/login" -ContentType "application/json" `
        -Body (@{ identifier = $id; password = $Password } | ConvertTo-Json)
    return $r
}
function AuthHeader($t) { @{ Authorization = "Bearer $t" } }

$student = Login "sandbox.student@nibras.test"

if ($PaymentId) {
    $p = Invoke-RestMethod -Method Post -Uri "$api/payments/$PaymentId/sync" -Headers (AuthHeader $student.accessToken)
    Write-Host "Payment status after sync: $($p.status)  amount=$($p.amount) $($p.currency)  paidAt=$($p.paidAtUtc)  refunded=$($p.refundedAmount)"
    exit 0
}

if ($CancelBookingId) {
    $c = Invoke-RestMethod -Method Post -Uri "$api/bookings/$CancelBookingId/cancel" -Headers (AuthHeader $student.accessToken) `
        -ContentType "application/json" -Body (@{ reason = "sandbox refund test" } | ConvertTo-Json)
    Write-Host "Cancelled: status=$($c.status)"
    Write-Host "Wait ~1 minute for the refund job, then run with -PaymentId <id> to see refunded amount."
    exit 0
}

$teacher = Login "sandbox.teacher@nibras.test"
$tid = $teacher.user.id

$subjects = Invoke-RestMethod -Uri "$api/subjects"
$stages = Invoke-RestMethod -Uri "$api/education-stages"
$math = @($subjects | Where-Object { $_.nameEn -eq "Mathematics" })[0]
$stage = @($stages | Sort-Object sortOrder)[0]

$slots = Invoke-RestMethod -Uri "$api/teachers/$tid/availability?mode=Online"
if (-not $slots -or @($slots).Count -eq 0) { throw "No open slots. Restart the API with -SandboxUsers." }
if ($SlotIndex -ge @($slots).Count) { throw "Only $(@($slots).Count) slots available." }
$slot = @($slots)[$SlotIndex]
Write-Host "Slot: $($slot.startLocal)"

$key = [guid]::NewGuid().ToString()
$booking = Invoke-RestMethod -Method Post -Uri "$api/bookings" -Headers ((AuthHeader $student.accessToken) + @{ "Idempotency-Key" = $key }) `
    -ContentType "application/json" -Body (@{
        slotId = $slot.slotId; subjectId = $math.id; stageId = $stage.id; mode = "Online"; guardianAcknowledged = $false
    } | ConvertTo-Json)
Write-Host "Booking $($booking.id) status=$($booking.status)"

$acc = Invoke-RestMethod -Method Post -Uri "$api/bookings/$($booking.id)/accept" -Headers (AuthHeader $teacher.accessToken)
Write-Host "Accepted: status=$($acc.status)"

$pay = Invoke-RestMethod -Method Post -Uri "$api/bookings/$($booking.id)/payments" `
    -Headers ((AuthHeader $student.accessToken) + @{ "Idempotency-Key" = [guid]::NewGuid().ToString() })
Write-Host ""
Write-Host "PaymentId   : $($pay.id)"
Write-Host "Amount      : $($pay.amount) $($pay.currency)  provider=$($pay.provider)"
Write-Host "checkoutUrl : $($pay.checkoutUrl)"
Write-Host ""
Write-Host "Open the checkoutUrl and pay with a Moyasar TEST card. Then watch the API window for the webhook and run:"
Write-Host "  scripts\sandbox-flow.ps1 -PaymentId $($pay.id)"
Write-Host "To test a refund later: scripts\sandbox-flow.ps1 -CancelBookingId $($booking.id)"
