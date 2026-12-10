# D3: default phase is read-only/model-free preparation. Commission is separately authorized.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidateSet('Prepare','Commission')][string]$Phase = 'Prepare',
    [string]$DraftReport,
    [string]$RepairReport,
    [string]$PreviewReport,
    [string]$Confirmation
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$branch = 'feature/v8-actual-candidate-qualification'
$draftHash = '9ee711be1e5880367efde5ff3f258f69770bfadb1e4819e03e2547cbd009f031'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Read-Json([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
function Assert-Clean {
    if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$' -or
        (Git @('branch','--show-current')) -cne $branch -or (Git @('rev-parse','HEAD')) -cne $ExpectedCommit -or
        (Git @('status','--porcelain','--untracked-files=all'))) { throw 'Expected clean qualification branch/commit required' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
Assert-Clean
if (@(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' }).Count -ne 0 -or
    (Test-Path Env:CA_BEHAVIORAL_DRIVER_PINS_JSON) -or
    @(Get-ChildItem Env: | Where-Object { $_.Name -match '^NODE_|^OPENSSL_(CONF|MODULES)$' -and $_.Value }).Count -ne 0) {
    throw 'Clear existing qualification and Node opt-ins first'
}
if (!$DraftReport) {
    $DraftReport = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-SourceDiagnostic\34822ed4de20-be3fcd0f2c6e4a019bed06a51646b48b\cohort-draft.json'
}
$DraftReport = (Get-Item -LiteralPath $DraftReport).FullName
$draft = Read-Json $DraftReport
if ($draft.planSha256 -cne $draftHash -or $draft.plan.implementationCommit -cne '34822ed4de207a6588b86b4747207018a809c571' -or
    $draft.plan.cohortCommissioned -ne $false -or $draft.plan.actualInferenceRequested -ne $false) { throw 'Exact validated D2 draft required' }
$draftFileHash = Hash $DraftReport
if (!$RepairReport) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-RetainedRepair') -Filter 'staged-successor.json' -Recurse -File |
        Where-Object { (Hash $_.FullName) -ceq $draft.plan.historicalEvidence.reportSha256 })
    if ($matches.Count -ne 1) { throw 'Expected one exact retained repair report; specify -RepairReport if ambiguous' }
    $RepairReport = $matches[0].FullName
}
$RepairReport = (Get-Item -LiteralPath $RepairReport).FullName
$repairHash = Hash $RepairReport
if ($repairHash -cne $draft.plan.historicalEvidence.reportSha256) { throw 'Retained report hash mismatch' }
$ledger = Join-Path $env:LOCALAPPDATA ('CodingAssistant-V8-BoundedCohort\' + $draftHash)
if ((Test-Path -LiteralPath $ledger) -and @(Get-ChildItem -LiteralPath $ledger -Force).Count -ne 0) {
    throw 'Cohort consumed or interrupted. Preserve ledger; no replay or refund.'
}
if ($Phase -ceq 'Prepare' -and ($Confirmation -or $PreviewReport)) { throw 'Prepare cannot accept authority' }
if ($Phase -ceq 'Commission') {
    if (!$PreviewReport -or $Confirmation -cnotmatch '^AUTHORIZE V8 BOUNDED COHORT [a-f0-9]{64}$') { throw 'Exact separate owner confirmation required' }
    $PreviewReport = (Get-Item -LiteralPath $PreviewReport).FullName
    $preview = Read-Json $PreviewReport
    if ($preview.commit -cne $ExpectedCommit -or $preview.phase -cne 'Prepare' -or
        $preview.stage -cne 'AwaitingExactCohortAuthorization' -or $preview.passed -ne $true -or
        $preview.confirmation -cne $Confirmation -or $preview.binding.draftSha256 -cne $draftHash -or
        $preview.binding.draftFileSha256 -cne $draftFileHash -or $preview.binding.repairReportSha256 -cne $repairHash -or
        $preview.cohortCommissioned -ne $false -or $preview.actualInferenceRequested -ne $false) { throw 'Preview mismatch' }
}
$base = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-BoundedCohortPreparation'
$out = Join-Path $base ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
$report = Join-Path (Join-Path $out 'private-cohort') 'commission.json'
$values = @{
    CA_V8_BOUNDED_COHORT = '1'
    CA_V8_BOUNDED_PHASE = $Phase
    CA_V8_BOUNDED_DRAFT = $DraftReport
    CA_V8_BOUNDED_REPAIR = $RepairReport
    CA_V8_BOUNDED_PREVIEW = $PreviewReport
    CA_V8_BOUNDED_CONFIRMATION = $Confirmation
    CA_V8_REPO = $root
    CA_V8_COMMIT = $ExpectedCommit
    CA_V8_REPORT = $report
}
$previous = @{}
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit | Phase: $Phase"
Write-Host "D2 draft: $DraftReport | SHA256: $draftHash"
Write-Host 'Production execution: DISABLED'
Push-Location $PSScriptRoot
try {
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    if ($Phase -ceq 'Prepare') {
        & dotnet.exe test --solution CodingAssistant.slnx --no-build --no-progress --no-ansi
        if ($LASTEXITCODE -ne 0) { throw 'Backend regression failed' }
        & dotnet.exe ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --no-build
        if ($LASTEXITCODE -ne 0) { throw 'EF consistency failed' }
    }
    foreach ($key in $values.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$values[$key],'Process')
    }
    & dotnet.exe test --project tests/CodingAssistant.Host.Tests --no-build --filter Actual_bounded_cohort_preparation_or_commission --output Detailed --no-progress --no-ansi
    if ($LASTEXITCODE -ne 0) { throw 'Bounded cohort phase failed' }
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing cohort report' }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.phase -cne $Phase -or $data.passed -ne $true -or
        $data.generatedSourceExecuted -ne $false -or $data.executionEnabled -ne $false -or
        $data.coverageApproved -ne $false -or $data.runtimeQualified -ne $false -or $data.productAccepted -ne $false -or
        $data.historicalEvidenceReadbackPassed -ne $true -or $data.binding.draftSha256 -cne $draftHash -or
        $data.binding.draftFileSha256 -cne $draftFileHash -or $data.binding.repairReportSha256 -cne $repairHash) { throw 'Incomplete cohort evidence' }
    if ((Hash $DraftReport) -cne $draftFileHash -or (Hash $RepairReport) -cne $repairHash) { throw 'Historical files changed' }
    Assert-Clean
    if ($Phase -ceq 'Prepare') {
        if ($data.stage -cne 'AwaitingExactCohortAuthorization' -or $data.cohortCommissioned -ne $false -or
            $data.actualInferenceRequested -ne $false -or $data.confirmation -cnotmatch '^AUTHORIZE V8 BOUNDED COHORT [a-f0-9]{64}$') { throw 'Invalid preparation' }
        Write-Host 'V8_BOUNDED_COHORT_PREPARATION_PASS' -ForegroundColor Green
        Write-Host "Private preview: $report"
        Write-Host $data.confirmation
    } else {
        if ($data.stage -cne 'CompleteSourceOnlyCohort' -or $data.cohortCommissioned -ne $true -or
            $data.actualInferenceRequested -ne $true -or @($data.candidates).Count -ne 2) { throw 'Incomplete source-only cohort' }
        Write-Host 'V8_BOUNDED_COHORT_SOURCE_ONLY_PASS' -ForegroundColor Green
        Write-Host "Private result: $report"
    }
} catch {
    Write-Host "V8_BOUNDED_COHORT_$($Phase.ToUpperInvariant())_FAIL" -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Read-Json $report | Select-Object commit,phase,stage,failureType,failureSourceFrames,cohortCommissioned,actualInferenceRequested | Format-List
        Write-Host "Private report: $report"
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
}
