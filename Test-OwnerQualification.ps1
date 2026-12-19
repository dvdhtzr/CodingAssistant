# One consolidated V7 owner-host compatibility run. No generated execution or Docker mutation.
[CmdletBinding()]
param(
    [string]$ReceiptNames = $env:CODINGASSISTANT_TEST_PILOT_RECEIPTS
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) {
    throw 'Owner qualification requires Windows.'
}

function Invoke-Checked {
    param([string]$Executable, [string[]]$Arguments)
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Qualification step failed (exit $LASTEXITCODE): $Executable $($Arguments[0])"
    }
}

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$head = & git -C $repo rev-parse HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot resolve repository revision.' }
$dirty = & git -C $repo status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Qualification requires a clean checkout.' }
Write-Host "V7 qualification revision: $head"

$local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
if ([string]::IsNullOrEmpty($local) -or
    -not [string]::Equals($env:LOCALAPPDATA, $local, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'LOCALAPPDATA must match the actual Windows owner folder.'
}

$journal = Join-Path $local 'CodingAssistant\pilot-attempts'
if (-not (Test-Path -LiteralPath $journal -PathType Container) -or
    (Test-Path -LiteralPath (Join-Path $journal 'active'))) {
    throw 'Existing private archived journal required; active journal blocks qualification. Do not delete or alter it.'
}

$receiptDirectory = Join-Path $local 'CodingAssistant\qualifications'
if (-not (Test-Path -LiteralPath $receiptDirectory -PathType Container)) {
    throw 'Existing historical qualification receipts are required.'
}

# Select only if each of the ten exact historical stage/status pairs has one
# candidate; otherwise require the original explicit ordered selection.
$stages = @(
    @('AET-8-pilot-durable-lifecycle', 'PILOT_DURABLE_FIXED_CONTROL_PASS'),
    @('AET-8-pilot-negative-controls', 'PILOT_DURABLE_NEGATIVE_CONTROLS_PASS'),
    @('AET-8-pilot-real-interruption-controls', 'PILOT_REAL_INTERRUPTION_CONTROLS_PASS'),
    @('AET-8-pilot-durable-lifecycle', 'PILOT_BROWSER_BOUNDARY_PASS'),
    @('AET-8-pilot-build-controls', 'PILOT_BUILD_CONTROLS_PASS'),
    @('AET-8-pinned-dispatch-control', 'PILOT_PINNED_DISPATCH_PASS'),
    @('AET-8-pinned-dispatch-interruption-controls', 'PILOT_PINNED_INTERRUPTION_CONTROLS_PASS'),
    @('AET-8-windows-job-ownership', 'PILOT_JOB_OWNERSHIP_PASS'),
    @('AET-8-windows-job-fixed-io', 'PILOT_JOB_FIXED_IO_PASS'),
    @('AET-8-windows-job-io-interruptions', 'PILOT_JOB_IO_INTERRUPTION_PASS')
)

if ([string]::IsNullOrWhiteSpace($ReceiptNames)) {
    $candidates = @(
        Get-ChildItem -LiteralPath $receiptDirectory -File -Filter 'windows-static-web-*.json' |
            Where-Object { $_.Name -cmatch '^windows-static-web-[a-f0-9]{12}\.json$' -and
                $_.Length -le 1048576 -and -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
            ForEach-Object {
                try {
                    $metadata = Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
                    if ($metadata.PSObject.Properties['stage'] -and $metadata.PSObject.Properties['status']) {
                        [pscustomobject]@{ Name = $_.Name; Stage = $metadata.stage; Status = $metadata.status }
                    }
                } catch {
                    # Unreadable files are not qualification evidence.
                }
            }
    )
    $selected = @()
    $ambiguous = $false
    foreach ($stage in $stages) {
        $matchesForStage = @($candidates | Where-Object { $_.Stage -ceq $stage[0] -and $_.Status -ceq $stage[1] })
        Write-Host "$($stage[0]) / $($stage[1]): $($matchesForStage.Count) candidate(s)"
        foreach ($match in $matchesForStage) { Write-Host "  $($match.Name)" }
        if ($matchesForStage.Count -ne 1) { $ambiguous = $true }
        else { $selected += $matchesForStage[0].Name }
    }
    if ($ambiguous) {
        throw 'Missing or ambiguous historical selection. Supply -ReceiptNames with the original ten semicolon-separated basenames, in the order above.'
    }
    $ReceiptNames = $selected -join ';'
}

$names = @($ReceiptNames.Split(';'))
if ($names.Count -ne 10 -or @($names | Select-Object -Unique).Count -ne 10 -or
    @($names | Where-Object { $_ -cnotmatch '^windows-static-web-[a-f0-9]{12}\.json$' }).Count -ne 0) {
    throw 'Exactly ten unique historical receipt basenames required.'
}
foreach ($name in $names) {
    if (-not (Test-Path -LiteralPath (Join-Path $receiptDirectory $name) -PathType Leaf)) {
        throw "Historical receipt missing: $name"
    }
}

$node = (Get-Command node.exe -CommandType Application | Select-Object -First 1).Source
$docker = (Get-Command docker.exe -CommandType Application | Select-Object -First 1).Source
$settings = @{
    CA_V2_OWNER_QUALIFY = '1'
    CA_V2_OWNER_REPO = $repo
    CA_V2_NATIVE_TEST_NODE = $node
    CA_V2_NATIVE_TEST_NODE_SHA256 = (Get-FileHash -LiteralPath $node -Algorithm SHA256).Hash.ToLowerInvariant()
    CA_V2_OWNER_DOCKER = $docker
    CA_V2_OWNER_DOCKER_SHA256 = (Get-FileHash -LiteralPath $docker -Algorithm SHA256).Hash.ToLowerInvariant()
    CODINGASSISTANT_TEST_PILOT_RECEIPTS = $ReceiptNames
}
$original = @{}
foreach ($key in $settings.Keys) {
    $original[$key] = [Environment]::GetEnvironmentVariable($key, 'Process')
}

Push-Location $repo
try {
    foreach ($key in $settings.Keys) {
        [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process')
    }
    Invoke-Checked $node @('--test', 'tests/m4/test_m4_native_exact_cleanup.mjs')
    Set-Location (Join-Path $repo 'v2')
    Invoke-Checked 'dotnet' @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked 'dotnet' @('build', 'CodingAssistant.slnx')
    Invoke-Checked 'dotnet' @('test', '--solution', 'CodingAssistant.slnx')
    if (Test-Path -LiteralPath (Join-Path $journal 'active')) {
        throw 'Active journal observed after qualification; no success marker.'
    }
    Write-Host 'V7_OWNER_READ_ONLY_COMPATIBILITY_PASS'
    Write-Host 'Historical compatibility only. No generated dispatch, new cleanup receipt, runtime promotion or cutover.'
} finally {
    Pop-Location
    foreach ($key in $original.Keys) {
        [Environment]::SetEnvironmentVariable($key, $original[$key], 'Process')
    }
}
