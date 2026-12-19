# Retained D11 candidates only. Prepare validates on a disposable snapshot;
# Review is explicitly gated by the accepted model-free report and both owner confirmations.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidateSet('Prepare','Review')][string]$Phase = 'Prepare',
    [Parameter(Mandatory=$true)][string[]]$MappingConfirmations,
    [string]$D11PreparationEvidence,
    [string]$CoverageValidationEvidence
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-actual-candidate-qualification'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain','--untracked-files=all')) { throw 'Dirty worktree' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$baseline = '787022db76e2bd43a6f33db9042f6db9deef7950'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/Test-V8D11RetainedCoverage.ps1',
    'v2/tests/CodingAssistant.Host.Tests/D11RetainedCoverageTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -ne 0 -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count -ne 0) { throw 'D11 retained coverage delta is not exact' }
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' })
if ($optIns.Count -gt 0) { throw "Clear existing qualification overrides: $($optIns.Name -join ', ')" }
$required = @(
    'APPROVE COVERAGE MAPPING e31502b8f22442339bace31a6ded88215e0f05f2879502874f21fc1197e2b358',
    'APPROVE COVERAGE MAPPING ee470366f90a60a6768e3e4a6ab367b434408b0baba08cf3a9d4f77fa9b50efd'
)
if ($MappingConfirmations.Count -ne 2 -or @($required | Where-Object { $_ -cnotin $MappingConfirmations }).Count -ne 0) {
    throw 'Both exact owner mapping confirmations are required.'
}
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Read-Json([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
$prior = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveLiveAdapter'
$commission = Join-Path $prior '787022db76e2-147c3ca40bbf4929929f042f2e60c2ed\d11-live-validation.json'
$preview = Join-Path $prior '787022db76e2-96eba81cb1e34901ba4437584d2aa216\d11-live-validation.json'
$failed = Join-Path $prior '787022db76e2-7c73713d15eb45f0bf199093e9a31bd9\d11-live-validation.json'
$commissionData = Read-Json $commission
$previewData = Read-Json $preview
$binding = '2244a76e0b42180f93c05a5142b7843aff9379b21523749918d9433471878ec6'
if ($commissionData.status -cne 'Passed' -or $commissionData.marker -cne 'V8_D11_LIVE_SOURCE_ONLY_PASS' -or
    $commissionData.bindingSha256 -cne $binding -or $commissionData.commit -cne $baseline -or
    $previewData.status -cne 'Passed' -or $previewData.marker -cne 'V8_D11_LIVE_ADAPTER_PASS' -or
    $previewData.bindingSha256 -cne $binding -or $previewData.commit -cne $baseline) { throw 'Accepted commission or preview mismatch' }
if (!$D11PreparationEvidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectivePreparationValidation') -Filter 'd11-preparation-validation.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq 'efb8445b331f9c93b58f21aeaa52b98dc466bf6d' -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq 'V8_D11_PREPARATION_FOUNDATION_PASS'
        })
    if ($matches.Count -ne 1) { throw 'Expected one accepted D11 foundation; supply -D11PreparationEvidence if ambiguous' }
    $D11PreparationEvidence = $matches[0].FullName
}
$D11PreparationEvidence = (Get-Item -LiteralPath $D11PreparationEvidence).FullName
$inputs = @($commission,$preview,$failed,$commissionData.privateReview,$previewData.privateReview,$D11PreparationEvidence)
if ($Phase -ceq 'Prepare' -and $CoverageValidationEvidence) { throw 'Prepare does not accept actual QA authorization' }
if ($Phase -ceq 'Review') {
    if (!$CoverageValidationEvidence) { throw 'Accepted retained coverage validation required' }
    $CoverageValidationEvidence = (Get-Item -LiteralPath $CoverageValidationEvidence).FullName
    $accepted = Read-Json $CoverageValidationEvidence
    if ($accepted.commit -cne $ExpectedCommit -or $accepted.marker -cne 'V8_D11_RETAINED_COVERAGE_PASS' -or $accepted.status -cne 'Passed' -or
        $accepted.reportSha256 -cne (Hash $accepted.privateReview)) { throw 'Accepted coverage validation mismatch' }
    $inputs += @($CoverageValidationEvidence,$accepted.privateReview)
}
$inputHashes = @{}
foreach ($file in $inputs) { $inputHashes[$file] = Hash $file }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11RetainedCoverage') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd11-retained-coverage.json'
$mode = if ($Phase -ceq 'Prepare') { 'ModelFree' } else { 'IndependentLocalQA' }
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); phase=$Phase; mode=$mode; actualInferenceRequested=$false; cohortCommissioned=$false; generatedSourceExecuted=$false; schemaChange=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd11-retained-coverage-validation.json') -Encoding UTF8 }
function RunStage([string]$Name,[string[]]$Arguments,[string]$Executable = 'dotnet.exe',[string]$WorkingDirectory = $v2) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; executable=$Executable; workingDirectory=$WorkingDirectory; arguments=$Arguments; exitCode=$null; seconds=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Write-Host ">> $Name | $Executable $($Arguments -join ' ')"
    SaveState
    $p = $null
    try {
        $p = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory $WorkingDirectory -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "$Name elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s" }
        $row.exitCode = $p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        $row.seconds = [Math]::Round($timer.Elapsed.TotalSeconds,2)
        SaveState
        foreach ($file in @($stdout,$stderr)) {
            if (Test-Path -LiteralPath $file) {
                Get-Content -LiteralPath $file -Tail 25 | Write-Host
                if ($row.exitCode -ne 0) {
                    Select-String -LiteralPath $file -Pattern '^\s*failed ', 'Assert\.', 'error [A-Z]+[0-9]+:', 'error WHITESPACE:', 'Exception:' -Context 0,6 |
                        Select-Object -First 20 | ForEach-Object { Write-Host $_.ToString() }
                }
            }
        }
        Write-Host "$Name elapsed $($row.seconds)s | exit $($row.exitCode)"
    }
}
$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Phase: $Phase | evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    if ($Phase -ceq 'Prepare') {
        RunStage 'retained-coverage-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_retained_coverage_refuses_partial_swapped_or_foreign_authority','--output','Detailed','--no-progress','--no-ansi')
        if (!(Select-String -LiteralPath (Join-Path $out 'retained-coverage-controls.stdout.txt') -Pattern '^\s*passed .*\.D11_retained_coverage_refuses_partial_swapped_or_foreign_authority(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit control pass' }
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
        RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    }
    $values = @{
        CA_V8_D11_RETAINED_COVERAGE = '1'
        CA_V8_D11_RETAINED_PHASE = $Phase
        CA_V8_D11_RETAINED_COMMISSION_VALIDATION = $commission
        CA_V8_D11_RETAINED_PREVIEW_VALIDATION = $preview
        CA_V8_D11_PREPARATION_EVIDENCE = $D11PreparationEvidence
        CA_V8_D11_MAPPING_CONFIRMATIONS = (ConvertTo-Json -InputObject @($MappingConfirmations) -Compress)
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
        CA_V8_D11_RETAINED_REPORT = $report
    }
    if ($Phase -ceq 'Review') { $values['CA_V8_D11_RETAINED_VALIDATION'] = $CoverageValidationEvidence }
    $stage = if ($Phase -ceq 'Prepare') { 'owner-read-only-retained-coverage' } else { 'exact-retained-independent-qa' }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage $stage @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_retained_coverage_prepare_or_exact_independent_qa','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out ($stage+'.stdout.txt')) -Pattern '^\s*passed .*\.D11_retained_coverage_prepare_or_exact_independent_qa(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit retained coverage pass' }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.phase -cne $Phase -or $data.passed -ne $true -or
        $data.commissionSha256 -cne $binding -or $data.bindingSha256 -cnotmatch '^[a-f0-9]{64}$') { throw 'Invalid retained coverage report' }
    foreach ($flag in @('sourceRegenerated','generatedSourceExecuted','executionEnabled','coverageAuthorized','runtimeQualified','productAccepted')) {
        if ($data.$flag -ne $false) { throw "Unsafe or incomplete flag: $flag" }
    }
    if ($Phase -ceq 'Prepare') {
        if ($data.stage -cne 'AwaitingOwnerLocalIndependentQA' -or $data.actualQaRequested -ne $false -or
            $data.mappingApproved -ne $false -or $data.mappingApprovalCount -ne 0) { throw 'Preparation mutated retained authority' }
        $state.marker = 'V8_D11_RETAINED_COVERAGE_PASS'
    } else {
        if ($data.stage -cne 'AwaitingExactDiscrepancyReviewAndCoverageIntegration' -or $data.actualQaRequested -ne $true -or
            $data.mappingApproved -ne $true -or @($data.candidates).Count -ne 2) { throw 'Incomplete independent QA result' }
        $state.actualInferenceRequested = $true
        $state.marker = 'V8_D11_INDEPENDENT_QA_PASS'
    }
    foreach ($file in $inputs) { if ((Hash $file) -cne $inputHashes[$file]) { throw 'Historical evidence changed' } }
    Guard
    $state['bindingSha256'] = $data.bindingSha256
    $state['privateReview'] = $report
    $state['reportSha256'] = Hash $report
    $state.status = 'Passed'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private report: $report"
    Write-Host "Validation: $(Join-Path $out 'd11-retained-coverage-validation.json')"
    if ($Phase -ceq 'Review') { Write-Host 'Review exact original QA receipts before resolving discrepancies or integrating coverage.' }
} catch {
    $state.status = 'Failed'
    $state.marker = if ($Phase -ceq 'Prepare') { 'V8_D11_RETAINED_COVERAGE_FAIL' } else { 'V8_D11_INDEPENDENT_QA_FAIL' }
    $state.error = $_.Exception.Message
    if (Test-Path -LiteralPath $report) {
        $failure = Read-Json $report
        $state.actualInferenceRequested = $failure.actualQaRequested
        $failure | Select-Object commit,phase,stage,passed,actualQaRequested,mappingApprovalCount | Format-List
    } elseif ($Phase -ceq 'Review') {
        $state.actualInferenceRequested = $null
    }
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    if ($Phase -ceq 'Review') { Write-Warning 'Do not retry actual QA before durable claim and advisory job readback.' }
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
