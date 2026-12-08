# One owner-local entry point; default phase is unattended source-only preparation.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidateSet('Prepare','Coverage','Readiness','Positive','Negative')][string]$Phase = 'Prepare',
    [string]$PreparationReport,
    [string]$ResumeReport,
    [string[]]$MappingConfirmations,
    [string[]]$DiscrepancyConfirmations = @()
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$branch = 'feature/v8-actual-candidate-qualification'
$evidenceRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ActualCandidatePreparation'
$historical = Join-Path $evidenceRoot '31dca3efe643-70a416d1c10a48f78a50f9931496b9fb'
$cohort = 'actual-calculation-journal-replacement-v1'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
if ($env:OS -ne 'Windows_NT') { throw 'Windows owner-local qualification required' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
if ((Git @('branch','--show-current')) -cne $branch -or (Git @('rev-parse','HEAD')) -cne $ExpectedCommit -or
    (Git @('status','--porcelain','--untracked-files=all'))) { throw 'Expected clean qualification branch/commit required' }
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit | Phase: $Phase"
function Read-Evidence($file) { Get-Content -LiteralPath $file -Raw | ConvertFrom-Json }
function Find-Preparation {
    @(Get-ChildItem -LiteralPath $evidenceRoot -Directory | ForEach-Object {
        $file = Join-Path $_.FullName 'candidate-preparation.json'
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            $row = Read-Evidence $file
            if ($row.commit -ceq $ExpectedCommit -and $row.cohort -ceq $cohort -and
                $row.passed -eq $true -and $row.stage -ceq 'Complete' -and
                $row.sourceBuildPreflightPassed -eq $true -and $row.originalEvidenceReadbackPassed -eq $true) { Get-Item -LiteralPath $file }
        }
    })
}
if ($Phase -ceq 'Prepare') {
    if (@(Find-Preparation).Count -ne 0) { throw 'Successful same-commit replacement cohort already exists; use Coverage' }
    $old = Read-Evidence (Join-Path $historical 'candidate-preparation.json')
    if ($old.commit -cne '31dca3efe64310d042d7903be1bba31d714e0237' -or $old.passed -ne $true) { throw 'Original preparation evidence missing' }
    $positive = @($old.candidates | Where-Object { $_.scenario -ceq 'positive' })
    if ($positive.Count -ne 1 -or $positive[0].reviewFile -cne 'positive.review.json') { throw 'Original positive package required' }
    $file = Join-Path (Join-Path $historical 'private-candidates') $positive[0].reviewFile
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -cne $positive[0].reviewFileSha256) { throw 'Original package hash mismatch' }
    $package = Read-Evidence $file
    if (@($package.historicalReceiptNames).Count -ne 10) { throw 'Original ordered receipt selection missing' }
    if (!$ResumeReport) {
        $retainedFailure = Join-Path $evidenceRoot '575d44ca9191-c040d008bba344bd8c1b761243063a6e\candidate-preparation.json'
        if (Test-Path -LiteralPath $retainedFailure -PathType Leaf) { $ResumeReport = $retainedFailure }
        else { throw 'Exact retained failed-generation report required; do not regenerate the first positive run' }
    }
    & (Join-Path $PSScriptRoot 'Test-V8ActualCandidatePreparation.ps1') -ExpectedCommit $ExpectedCommit -Replacement -ResumeReport $ResumeReport `
        -TrustedReceiptName $package.binderPins.receiptName -ReceiptNames ($package.historicalReceiptNames -join ';')
    return
}
if (!$PreparationReport) {
    $preparations = @(Find-Preparation)
    if ($preparations.Count -ne 1) { throw 'Expected exactly one same-commit replacement preparation; specify -PreparationReport if ambiguous' }
    $PreparationReport = $preparations[0].FullName
}
$PreparationReport = (Get-Item -LiteralPath $PreparationReport).FullName
$prep = Read-Evidence $PreparationReport
if ($prep.cohort -cne $cohort -or $prep.commit -cne $ExpectedCommit -or $prep.passed -ne $true -or
    $prep.stage -cne 'Complete' -or $prep.sourceBuildPreflightPassed -ne $true) { throw 'Exact replacement preparation required' }
$workspace = Join-Path (Split-Path -Parent $PreparationReport) 'private-candidates'
if ($Phase -ceq 'Coverage') {
    & (Join-Path $PSScriptRoot 'Test-V8ActualCandidateCoverage.ps1') -ExpectedCommit $ExpectedCommit `
        -PreparationReport $PreparationReport -MappingConfirmations $MappingConfirmations -DiscrepancyConfirmations $DiscrepancyConfirmations
    return
}
$coverage = Get-ChildItem -LiteralPath $workspace -File -Filter 'coverage-review-*.json' | Where-Object {
    $row = Read-Evidence $_.FullName
    $row.commit -ceq $ExpectedCommit -and $row.preparationCommit -ceq $ExpectedCommit -and
    $row.cohort -ceq $cohort -and $row.passed -eq $true -and $row.stage -ceq 'Complete' -and
    $row.pendingDiscrepancies -eq 0 -and $row.nativePreviewCount -eq 2
} | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
if (!$coverage) { throw 'Completed replacement coverage required' }
if ($Phase -ceq 'Readiness') {
    & (Join-Path $PSScriptRoot 'Test-V8ActualCandidateOwnerSession.ps1') -ExpectedCommit $ExpectedCommit `
        -PreparationReport $PreparationReport -CoverageReport $coverage.FullName -Scenario readiness
    return
}
$ready = Get-ChildItem -LiteralPath $workspace -File -Filter 'owner-session-*.json' | Where-Object {
    $row = Read-Evidence $_.FullName
    $row.commit -ceq $ExpectedCommit -and $row.cohort -ceq $cohort -and $row.scenario -ceq 'readiness' -and
    $row.passed -eq $true -and $row.stage -ceq 'Complete' -and $row.readinessOnly -eq $true -and
    $row.originalEvidenceReadbackPassed -eq $true -and $row.generatedSourceExecuted -eq $false -and $row.actualConsentSupplied -eq $false
} | Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
if (!$ready) { throw 'Exact same-commit replacement readiness required' }
$scenario = if ($Phase -ceq 'Positive') { 'positive' } else { 'negative-history-persistence' }
& (Join-Path $PSScriptRoot 'Test-V8ActualCandidateOwnerSession.ps1') -ExpectedCommit $ExpectedCommit `
    -PreparationReport $PreparationReport -CoverageReport $coverage.FullName -ReadinessReport $ready.FullName -Scenario $scenario
