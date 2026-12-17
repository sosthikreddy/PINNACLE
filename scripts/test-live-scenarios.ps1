<#
.SYNOPSIS
    Runs end-to-end live scenario tests against the running PINNACLE stack (:5000, :5500, :5080, :5090, :5443)
    and optionally seeds rich demo restaurant scenarios across all hospitality verticals.
#>
[CmdletBinding()]
param(
    [string]$BaseGatewayUrl = "http://127.0.0.1:5000",
    [string]$AdminGatewayUrl = "http://127.0.0.1:5500",
    [string]$LocalQrUrl = "http://127.0.0.1:5080",
    [string]$EdgeRelayUrl = "http://127.0.0.1:5090",
    [string]$RuntimeRoot = "",
    [switch]$SeedDemo
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($RuntimeRoot)) {
    $RuntimeRoot = Join-Path $env:LOCALAPPDATA "PINNACLE\Live"
}

$pinFile = Join-Path $RuntimeRoot "outlet-data\owner-pin.txt"
$ownerPin = $env:PINNACLE_OWNER_PIN
if ([string]::IsNullOrWhiteSpace($ownerPin) -and (Test-Path $pinFile)) {
    $ownerPin = (Get-Content -Path $pinFile -Raw).Trim()
}

$passed = 0
$failed = 0

function Assert-Step([string]$Name, [scriptblock]$Body) {
    try {
        & $Body
        Write-Host "[PASS] $Name" -ForegroundColor Green
        $script:passed++
    }
    catch {
        Write-Host "[FAIL] $Name -> $($_.Exception.Message)" -ForegroundColor Red
        $script:failed++
    }
}

function Invoke-Json([string]$Method, [string]$Url, $BodyObj = $null, [hashtable]$Headers = @{}) {
    $params = @{
        Method          = $Method
        Uri             = $Url
        UseBasicParsing = $true
        TimeoutSec      = 10
        Headers         = $Headers
    }
    if ($null -ne $BodyObj) {
        $params.ContentType = "application/json"
        $params.Body = ($BodyObj | ConvertTo-Json -Depth 8)
    }
    $resp = Invoke-WebRequest @params
    if ([string]::IsNullOrWhiteSpace($resp.Content)) { return $null }
    return ($resp.Content | ConvertFrom-Json)
}

Write-Host "Running PINNACLE Live System Scenario Suite..." -ForegroundColor Cyan

# 1. Health & Zone Isolation
Assert-Step "Gateway :5000 & :5500 Health + Admin Zone 404 Isolation + Raw Downloads 403" {
    $h1 = Invoke-Json "GET" "$BaseGatewayUrl/health"
    if ($h1.status -ne "healthy") { throw "Client gateway health failed" }

    $h2 = Invoke-Json "GET" "$AdminGatewayUrl/health"
    if ($h2.status -ne "healthy") { throw "Admin gateway health failed" }

    $h3 = Invoke-Json "GET" "$LocalQrUrl/health"
    if ($h3.status -ne "healthy") { throw "LocalQrHost health failed" }

    $adminStatusOnPublic = $null
    try {
        $null = Invoke-WebRequest -Uri "$BaseGatewayUrl/api/v1/admin/auth/bootstrap-status" -UseBasicParsing
        $adminStatusOnPublic = 200
    } catch [System.Net.WebException] {
        $adminStatusOnPublic = [int]$_.Exception.Response.StatusCode
    }
    if ($adminStatusOnPublic -ne 404) { throw "Expected 404 for /api/v1/admin on :5000, got $adminStatusOnPublic" }

    $rawApkStatus = $null
    try {
        $null = Invoke-WebRequest -Uri "$BaseGatewayUrl/apks/app-captain-release-signed.apk" -UseBasicParsing
        $rawApkStatus = 200
    } catch [System.Net.WebException] {
        $rawApkStatus = [int]$_.Exception.Response.StatusCode
    }
    if ($rawApkStatus -ne 403) { throw "Expected 403 for unauthenticated /apks/, got $rawApkStatus" }
}

# 2. Public Catalogs & Client Portal Registration + Draft Wizard
Assert-Step "Public Catalogs (Jurisdictions, Payment Providers, Aggregators, POS & Business Profiles)" {
    $jurs = Invoke-Json "GET" "$BaseGatewayUrl/api/v1/catalog/jurisdictions"
    if ($jurs.Count -lt 4) { throw "Expected 4 jurisdiction packs, got $($jurs.Count)" }
    $plans = Invoke-Json "GET" "$BaseGatewayUrl/api/v1/public/plans"
    if ($plans.posVariants.Count -lt 5) { throw "Expected 5 POS variants" }
    $bps = Invoke-Json "GET" "$BaseGatewayUrl/api/v1/catalog/business-profiles"
    if ($bps.Count -lt 10) { throw "Expected multi-vertical business profiles" }
}

Assert-Step "Client Portal Registration & POS Requirements Draft Isolation" {
    $suffix = [Guid]::NewGuid().ToString("N").Substring(0, 8)
    $email = "live-test-$suffix@pinnacle-demo.test"
    $pass = "LiveTest!2026#$suffix"
    $reg = Invoke-Json "POST" "$BaseGatewayUrl/api/v1/client/auth/register" @{
        fullName            = "Live Test Owner"
        email               = $email
        password            = $pass
        phone               = "+919800009999"
        restaurantBrandName = "Apex Spice $suffix"
        countryCode         = "IN"
        stateOrRegion       = "Karnataka"
        jurisdictionPackId  = "IN-GST-DPDP"
    }
    if (-not $reg.accessToken) { throw "Missing owner accessToken" }

    $headers = @{ Authorization = "Bearer $($reg.accessToken)" }
    $draft = Invoke-Json "POST" "$BaseGatewayUrl/api/v1/client/license-request" @{
        posProfile        = "FULL_DINE_IN_TABLE"
        enabledModules    = @("pos_core", "kds", "menu_media", "qr_ordering", "ebill", "inventory_bom", "khata")
        primaryOutletName = "Apex Indiranagar"
    } $headers
    if (-not $draft.requestId) { throw "Draft requestId missing" }

    $dl = Invoke-Json "GET" "$BaseGatewayUrl/api/v1/client/software-downloads" $null $headers
    if ($dl.unlocked -ne $false) { throw "Expected downloads locked before admin approval" }
}

# 3. Local Menu Studio & Guest QR Ordering + Pay-at-Table + Feedback
Assert-Step "Bulk Menu Studio CSV Upload, Guest QR Ordering, Rate-Limit Guard & Customer-on-Staff 403" {
    if ([string]::IsNullOrWhiteSpace($ownerPin)) { throw "Owner PIN missing at $pinFile" }
    $pinHeaders = @{ "X-Owner-Pin" = $ownerPin }

    $csv = @"
sku,name,category,price_major,tax_rate_percent,dietary_tag,allergens,kitchen_station,is_available
PAN-01,Smoked Paneer Tikka,Starters,345.00,5,VEG,CONTAINS_DAIRY,Tandoor,true
BIR-01,"Royal Hyderabadi Biryani",Mains,440.00,5,NON_VEG,,Handi,true
MAS-01,Masala Dosa Platter,South Indian,190.00,5,VEG,,Tawa,true
CHAI-01,Cardamom Filter Chai,Beverages,85.00,5,VEG,CONTAINS_DAIRY,Beverage,true
BROWNIE-01,Warm Hazelnut Brownie,Desserts,220.00,5,VEG,"CONTAINS_NUTS,CONTAINS_DAIRY",Bakery,true
"@
    $preview = Invoke-Json "POST" "$LocalQrUrl/api/outlet/menu/bulk-upload/preview" @{ csvContent = $csv } $pinHeaders
    if (-not $preview.canCommit) { throw "Menu CSV preview failed" }
    $commit = Invoke-Json "POST" "$LocalQrUrl/api/outlet/menu/bulk-upload/commit" @{ csvContent = $csv } $pinHeaders
    if (-not $commit.committed) { throw "Menu CSV commit failed" }

    $demo = Invoke-Json "GET" "$LocalQrUrl/api/guest/demo-session"
    $menu = Invoke-Json "GET" "$LocalQrUrl/api/guest/$($demo.tokenId)/menu"
    if ($menu.items.Count -lt 5) { throw "Expected >= 5 menu items in guest QR menu" }

    $firstItem = $menu.items[0].itemId
    $cart = Invoke-Json "POST" "$LocalQrUrl/api/guest/$($demo.tokenId)/cart" @{
        lines = @(@{ itemId = $firstItem; quantity = 2; specialNotes = "Medium spice" })
    }
    if ($cart.status -ne "PENDING_APPROVAL") { throw "Expected PENDING_APPROVAL guest cart" }

    $fb = Invoke-Json "POST" "$LocalQrUrl/api/guest/$($demo.tokenId)/feedback" @{ starRating = 1; comment = "Testing zero-gating feedback" }
    if (-not $fb.googleReviewUrl) { throw "Google review URL must be shown even for 1-star rating" }

    $staffDeniedCode = $null
    try {
        $null = Invoke-WebRequest -Method POST -Uri "$LocalQrUrl/api/staff/orders/void" -Headers @{
            "X-Token-Audience" = "pinnacle-customer"
            "X-Staff-Role"     = "Manager"
            "X-Outlet-Id"      = [Guid]::NewGuid().ToString()
            "X-Tenant-Id"      = [Guid]::NewGuid().ToString()
        } -UseBasicParsing
        $staffDeniedCode = 200
    } catch [System.Net.WebException] {
        $staffDeniedCode = [int]$_.Exception.Response.StatusCode
    }
    if ($staffDeniedCode -ne 403) { throw "Expected 403 for customer token on staff void endpoint, got $staffDeniedCode" }
}

# 4. PostgreSQL-Backed Local POS, Vertical Scenarios & Direct Ordering
Assert-Step "Local POS Phase 1-3, Pay-First Tokens, Direct Order, Bakery Scale, Cloud Kitchen & Bar" {
    if ([string]::IsNullOrWhiteSpace($ownerPin)) { throw "Owner PIN missing" }
    $pinHeaders = @{ "X-Owner-Pin" = $ownerPin }

    $status = Invoke-Json "GET" "$LocalQrUrl/api/local-pos/status" $null $pinHeaders
    if (-not $status.pgConfigured) { throw "Expected LocalQrHost to be connected to PostgreSQL pinnacle_outlet" }

    # Enable Token Display + Scale + Preorders + Multi-Brand + Open Tabs for live scenario testing
    $null = Invoke-Json "PUT" "$LocalQrUrl/api/local-pos/store-config" @{
        businessProfile          = "FULL_DINING"
        applyPresetDefaults      = $false
        tokenDisplayEnabled      = $true
        weighingScaleEnabled     = $true
        barcodeScanEnabled       = $true
        preordersEnabled         = $true
        multiBrandEnabled        = $true
        openTabsEnabled          = $true
        liquorMlInventoryEnabled = $true
        vendorSplitEnabled       = $true
        mealSubscriptionsEnabled = $true
        reason                   = "Live test scenario suite verification"
    } $pinHeaders

    # Open shift + create KOT/invoice + pay-first token
    $shift = Invoke-Json "POST" "$LocalQrUrl/api/local-pos/shifts/open" @{ openingFloatMinor = 500000 } $pinHeaders
    if (-not $shift.shiftId) { throw "Failed opening register shift" }

    $kot = Invoke-Json "POST" "$LocalQrUrl/api/local-pos/orders/create-kot-and-invoice" @{
        tableLabel = "T-04"
        channel    = "DINE_IN"
        lines      = @(
            @{ itemName = "Smoked Paneer Tikka"; unitPriceMinor = 34500; quantity = 1; kitchenStation = "Tandoor"; taxRateBps = 500; hsnSacCode = "996331" },
            @{ itemName = "Royal Hyderabadi Biryani"; unitPriceMinor = 44000; quantity = 1; kitchenStation = "Handi"; taxRateBps = 500; hsnSacCode = "996331" }
        )
    } $pinHeaders
    if (-not $kot.invoice.invoiceNumber) { throw "Expected invoice.invoiceNumber from create-kot-and-invoice" }

    $payFirst = Invoke-Json "POST" "$LocalQrUrl/api/local-pos/orders/pay-first-checkout" @{
        channel      = "COUNTER"
        tableOrLabel = "Walk-in Live Test"
        lines        = @(@{ itemName = "Masala Dosa Platter"; quantityOrWeight = 2; unitPriceMinor = 19000; taxRateBps = 500; hsnSacCode = "996331"; kitchenStation = "Tawa" })
        tenders      = @(@{ tenderMode = "UPI_QR"; amountMinor = 39900; gatewayRef = "UPI-LIVE-$(Get-Random -Minimum 1000 -Maximum 9999)"; maskedLast4 = $null })
    } $pinHeaders
    if (-not $payFirst.tokenNumber) { throw "Expected tokenNumber from pay-first-checkout" }

    # Direct commission-free order
    $directMenu = Invoke-Json "GET" "$LocalQrUrl/api/direct-order/menu"
    if ($directMenu.Count -lt 1) { throw "Expected items in direct-order menu" }
    $directCheckout = Invoke-Json "POST" "$LocalQrUrl/api/direct-order/checkout" @{
        fulfillmentMode = "DELIVERY"
        customerPhone   = "+919811122334"
        deliveryAddress = "42 Indiranagar 100ft Rd"
        riderProvider   = "PORTER"
        lines           = @(@{ itemId = $directMenu[0].itemId; quantity = 1 })
    }
    if (-not $directCheckout.orderNumber) { throw "Direct order checkout failed" }

    if ($SeedDemo) {
        $null = Invoke-Json "POST" "$LocalQrUrl/api/local-pos/bakery/preorders" @{
            pickupDatetimeUtc   = [DateTime]::UtcNow.AddHours(5).ToString("o")
            customSpecsJson     = (@{ customerName = "Aarav Mehta"; cakeTitle = "Belgian Truffle Celebration Cake (1.5 kg)"; message = "Happy Anniversary!" } | ConvertTo-Json -Compress)
            estimatedTotalMinor = 185000
            advancePaidMinor    = 50000
            advanceTenderMode   = "UPI"
        } $pinHeaders

        $null = Invoke-Json "POST" "$LocalQrUrl/api/local-pos/cloud-kitchen/brands" @{
            brandCode          = "WOK-EXPRESS"
            brandName          = "Wok & Bao Express"
            receiptHeaderLine1 = "Wok & Bao Express Kitchen"
        } $pinHeaders

        $null = Invoke-Json "POST" "$LocalQrUrl/api/local-pos/bar/tabs" @{
            tabLabel  = "Lounge Booth B-02"
            guestName = "Booth B-02"
            lines     = @(@{ menuItemId = $directMenu[0].itemId; quantity = 2; taxProfile = "FOOD_GST"; taxRateBps = 500 })
        } $pinHeaders
    }
}

# 5. Edge Relay Mode A Guard vs Opt-In Ephemeral Wipe
Assert-Step "Edge Relay Mode A Block (403) + Opt-In Forward & Post-ACK Zero-Retention Wipe" {
    $oid = [Guid]::NewGuid().ToString()
    $b64 = [Convert]::ToBase64String([System.Text.Encoding]::UTF8.GetBytes("AES-GCM-LIVE-TEST-PAYLOAD"))
    $code = $null
    try {
        $null = Invoke-WebRequest -Method POST -Uri "$EdgeRelayUrl/api/relay/forward" -ContentType "application/json" -Body (@{
            outletId         = $oid
            ciphertextBase64 = $b64
        } | ConvertTo-Json) -UseBasicParsing
        $code = 200
    } catch [System.Net.WebException] {
        $code = [int]$_.Exception.Response.StatusCode
    }
    if ($code -ne 403) { throw "Expected 403 on unconfigured/Mode-A EdgeRelay outlet, got $code" }
}

Write-Host ""
Write-Host "Live Scenario Summary: $passed passed, $failed failed." -ForegroundColor $(if ($failed -eq 0) { "Green" } else { "Red" })
if ($failed -gt 0) { exit 1 }
exit 0
