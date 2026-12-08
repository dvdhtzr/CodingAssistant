# Model-free, source-only diagnostic controls and uncommissioned cohort draft.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$RepairReport
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$branch = 'feature/v8-actual-candidate-qualification'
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
$historical = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ActualCandidatePreparation\31dca3efe643-70a416d1c10a48f78a50f9931496b9fb'
$original = Read-Json (Join-Path $historical 'candidate-preparation.json')
if ($original.commit -cne '31dca3efe64310d042d7903be1bba31d714e0237' -or $original.passed -ne $true) { throw 'Original preparation evidence missing' }
$positive = @($original.candidates | Where-Object { $_.scenario -ceq 'positive' })
if ($positive.Count -ne 1 -or $positive[0].reviewFile -cne 'positive.review.json') { throw 'Original positive package required' }
$originalPackage = Join-Path $historical 'private-candidates\positive.review.json'
if ((Hash $originalPackage) -cne $positive[0].reviewFileSha256) { throw 'Original package hash mismatch' }
$pins = (Read-Json $originalPackage).binderPins
$node = $pins.nodeExecutable
if (!$node -or !(Test-Path -LiteralPath $node -PathType Leaf) -or (Hash $node) -cne $pins.nodeSha256) {
    throw 'Original pinned Node executable required'
}
$repairRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-RetainedRepair'
if (!$RepairReport) {
    $matches = @(Get-ChildItem -LiteralPath $repairRoot -Filter 'staged-successor.json' -Recurse -File | Where-Object {
        $row = Read-Json $_.FullName
        $row.commit -ceq '8fd550fd21c5585a622a64aa999c10fb39059d2c' -and $row.phase -ceq 'Repair' -and
        $row.stage -ceq 'CompleteStagedSourceOnlyRepair' -and $row.passed -eq $true -and
        $row.childRunId -ceq '9c7222c2787788bf929166543b903abf'
    })
    if ($matches.Count -ne 1) { throw 'Expected one exact successful retained report; specify -RepairReport if ambiguous' }
    $RepairReport = $matches[0].FullName
}
$RepairReport = (Get-Item -LiteralPath $RepairReport).FullName
$repairHash = Hash $RepairReport
$diagnostic = Join-Path $root 'tools/m4/v2_source_contract_diagnostic.mjs'
$diagnosticHash = Hash $diagnostic
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Write-Host "Read-only historical report: $RepairReport"
Write-Host 'No cohort commissioning, model inference, repair admission or runtime execution.'
Push-Location $PSScriptRoot
try {
    & $node (Join-Path $root 'tests/m4/test_m4_v2_candidate_source_preflight.mjs')
    if ($LASTEXITCODE -ne 0) { throw 'Frozen source preflight regression failed' }
    & $node (Join-Path $root 'tests/m4/test_m4_v2_source_contract_diagnostic.mjs')
    if ($LASTEXITCODE -ne 0) { throw 'Source diagnostic controls failed' }
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    & dotnet.exe test --solution CodingAssistant.slnx --no-build --no-progress --no-ansi
    if ($LASTEXITCODE -ne 0) { throw 'Backend regression failed' }
    & dotnet.exe ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --no-build
    if ($LASTEXITCODE -ne 0) { throw 'EF consistency failed' }

    $output = & $node $diagnostic prepare $RepairReport $repairHash $ExpectedCommit
    if ($LASTEXITCODE -ne 0) { throw 'Retained source diagnostic or cohort draft failed' }
    $data = $output | ConvertFrom-Json
    if ($data.plan.implementationCommit -cne $ExpectedCommit -or
        $data.plan.historicalEvidence.reportSha256 -cne $repairHash -or
        $data.plan.state -cne 'DRAFT_REQUIRES_LOCAL_VALIDATION_AND_SEPARATE_COMMISSIONING' -or
        $data.plan.cohortCommissioned -ne $false -or $data.plan.actualInferenceRequested -ne $false -or
        $data.plan.executionEnabled -ne $false -or $data.plan.generatedSourceExecuted -ne $false -or
        $data.plan.runtimeQualified -ne $false -or $data.plan.productAccepted -ne $false -or
        $data.plan.coverageApproved -ne $false -or $data.plan.maximumActualGenerations -ne 2 -or
        $data.plan.maximumRepairAdmissions -ne 0 -or @($data.plan.criteria).Count -ne 7 -or
        $data.planSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $data.diagnostic.disposition -cne 'SOURCE_CONTRACT_VIOLATIONS') { throw 'Incomplete draft evidence' }
    foreach ($code in @('NATIVE_DISPLAY_OUTPUT_REQUIRED','NATIVE_HISTORY_SECTION_REQUIRED','REQUIRED_BUTTON_NAME_BACK_RECALL',
        'LITERAL_BUTTON_ACTION_ROUTE_REVIEW','CLEAR_RECALL_STATE_REVIEW','BACKSPACE_RECALL_ROUTE_REVIEW')) {
        if ($code -cnotin @($data.diagnostic.findings.code)) { throw "Expected retained diagnostic missing: $code" }
    }
    if ((Hash $RepairReport) -cne $repairHash -or (Hash $diagnostic) -cne $diagnosticHash -or
        (Hash $originalPackage) -cne $positive[0].reviewFileSha256 -or (Hash $node) -cne $pins.nodeSha256) {
        throw 'Evidence or diagnostic changed'
    }
    Assert-Clean
    $out = Join-Path $env:LOCALAPPDATA ('CodingAssistant-V8-SourceDiagnostic\' + $ExpectedCommit.Substring(0,12) + '-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $out | Out-Null
    $report = Join-Path $out 'cohort-draft.json'
    [IO.File]::WriteAllText($report, [string]$output, [Text.UTF8Encoding]::new($false))
    Write-Host 'V8_SOURCE_PREQUALIFICATION_DIAGNOSTIC_PASS' -ForegroundColor Green
    Write-Host "Draft report: $report"
    Write-Host "Draft SHA256: $($data.planSha256)"
    $data.diagnostic.findings | Select-Object code,severity,file,criterionIds | Format-Table -AutoSize
    Write-Host 'No commissioning or inference performed. Separate owner decision and commissioning implementation required.'
} catch {
    Write-Host 'V8_SOURCE_PREQUALIFICATION_DIAGNOSTIC_FAIL' -ForegroundColor Red
    throw
} finally {
    Pop-Location
}
