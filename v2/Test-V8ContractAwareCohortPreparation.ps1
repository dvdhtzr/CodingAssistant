# D6 read-only preparation; there is deliberately no Commission switch or confirmation input.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$D5Evidence,
    [string]$DraftReport,
    [string]$RepairReport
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
# D6 permits only the reviewed preparation surface. No evaluator or historical script changes.
$baseline = '4a6b5180882411266a9c975e2236ccd1c9ee4d9d'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/docs/V8_CONTRACT_AWARE_COHORT_ADR.md',
    'v2/Test-V8ContractAwareCohortPreparation.ps1',
    'v2/src/CodingAssistant.Application/Engineering/BoundedSourceDiagnostic.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/EfEngineeringStore.cs',
    'v2/tests/CodingAssistant.Host.Tests/ActualCandidatePreparationTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/ContractAwareCohortPreparationTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/ContractAwareCohortHistory.cs',
    'v2/tests/CodingAssistant.Host.Tests/ActualContractAwareCohortPreparationTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/ContractAwareCohortLedgerTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
$unexpected = @($changed | Where-Object { $_ -cnotin $allowed })
$missing = @($allowed | Where-Object { $_ -cnotin $changed })
if ($unexpected.Count -gt 0 -or $missing.Count -gt 0) {
    throw "D6 scope mismatch: unexpected [$($unexpected -join ', ')]; missing [$($missing -join ', ')]"
}
$d4Commit = 'cdd5ed441b3acced1a1b4f0524741b6c83975744'
Git @('merge-base','--is-ancestor',$d4Commit,$ExpectedCommit) | Out-Host
if (Git @('diff','--name-only',$d4Commit,$ExpectedCommit,'--','tools','src/CodingAssistant.Web/tests/browser/fixtures/calculation-journal')) {
    throw 'The D4 diagnostic, evaluator or qualification tooling changed'
}
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' })
if ($optIns.Count -gt 0) { throw "Clear existing qualification/Node overrides: $($optIns.Name -join ', ')" }
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Read-Json([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
$d5Commit = 'a7e60fff0bd86bf439b1f8caec2c77b9b34b3068'
if (!$D5Evidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-TaskSourceContract') -Filter 'task-source-contract-evidence.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $d5Commit -and $candidate.marker -ceq 'V8_TASK_SOURCE_CONTRACT_PASS' -and $candidate.status -ceq 'Passed'
        })
    if ($matches.Count -ne 1) { throw 'Expected one exact D5 passing report; specify -D5Evidence if ambiguous' }
    $D5Evidence = $matches[0].FullName
}
$D5Evidence = (Get-Item -LiteralPath $D5Evidence).FullName
$d5 = Read-Json $D5Evidence
if ($d5.commit -cne $d5Commit -or $d5.marker -cne 'V8_TASK_SOURCE_CONTRACT_PASS' -or $d5.status -cne 'Passed') { throw 'Exact D5 pass required' }
$d5Hash = Hash $D5Evidence
if (!$DraftReport) {
    $DraftReport = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-SourceDiagnostic\34822ed4de20-be3fcd0f2c6e4a019bed06a51646b48b\cohort-draft.json'
}
$DraftReport = (Get-Item -LiteralPath $DraftReport).FullName
$draft = Read-Json $DraftReport
$draftHash = '9ee711be1e5880367efde5ff3f258f69770bfadb1e4819e03e2547cbd009f031'
if ($draft.planSha256 -cne $draftHash) { throw 'Exact D4 draft required' }
$draftFileHash = Hash $DraftReport
if (!$RepairReport) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-RetainedRepair') -Filter 'staged-successor.json' -Recurse -File |
        Where-Object { (Hash $_.FullName) -ceq $draft.plan.historicalEvidence.reportSha256 })
    if ($matches.Count -ne 1) { throw 'Expected one exact retained repair report; specify -RepairReport if ambiguous' }
    $RepairReport = $matches[0].FullName
}
$RepairReport = (Get-Item -LiteralPath $RepairReport).FullName
$repairHash = Hash $RepairReport
if ($repairHash -cne $draft.plan.historicalEvidence.reportSha256) { throw 'Retained repair report mismatch' }
$ledger = Join-Path $env:LOCALAPPDATA ('CodingAssistant-V8-BoundedCohort\' + $draftHash)
if (!(Test-Path -LiteralPath (Join-Path $ledger 'commission.claim')) -or
    !(Test-Path -LiteralPath (Join-Path $ledger 'positive.diagnostic.json'))) {
    throw 'Consumed D4 historical evidence is required'
}
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ContractAwarePreparation') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd6-preparation.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); mode='ModelFree'; actualInferenceRequested=$false; cohortCommissioned=$false; generatedSourceExecuted=$false; schemaChange=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd6-validation-evidence.json') -Encoding UTF8 }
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
Write-Host "Evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    RunStage 'contract-aware-preparation' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Contract_aware_preparation','--output','Detailed','--no-progress','--no-ansi')
    $required = @(
        'Contract_aware_preparation_preserves_oracle_and_uses_distinct_stable_identities',
        'Contract_aware_preparation_binding_refuses_tampered_review_and_old_identity',
        'Contract_aware_preparation_admission_is_closed_even_with_fabricated_grant',
        'Contract_aware_preparation_slots_refuse_wrong_identity_order_and_replay',
        'Contract_aware_preparation_requires_complete_model_free_D5_evidence'
    )
    foreach ($test in $required) {
        if (!(Select-String -LiteralPath (Join-Path $out 'contract-aware-preparation.stdout.txt') -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'(?:\s*\(|\()') -Quiet)) {
            throw "Missing explicit passing test: $test"
        }
    }
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $values = @{
        CA_V8_D6_PREPARE = '1'
        CA_V8_BOUNDED_DRAFT = $DraftReport
        CA_V8_BOUNDED_REPAIR = $RepairReport
        CA_V8_D5_EVIDENCE = $D5Evidence
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
        CA_V8_REPORT = $report
    }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage 'owner-read-only-preparation' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_contract_aware_cohort_preparation_is_read_only','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'owner-read-only-preparation.stdout.txt') -Pattern '^\s*passed .*\.Actual_contract_aware_cohort_preparation_is_read_only(?:\s*\(|\()' -Quiet)) {
        throw 'Missing explicit passing owner preparation test'
    }
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing D6 private report' }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.version -cne 'v8-contract-aware-d6-v1' -or
        $data.stage -cne 'AwaitingCommissioningAdapterReview' -or $data.passed -ne $true -or
        $data.historicalEvidenceReadbackPassed -ne $true -or $data.contractReviewPassed -ne $true -or
        $data.bindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or $data.binding.d5EvidenceSha256 -cne $d5Hash -or
        $data.binding.priorDraftSha256 -cne $draftHash -or
        $data.binding.consumedBindingSha256 -cne '950e8777f99f8ef45063ba141e72d7ae4a2f18e02f1b23f532fe39cf1f245945' -or
        $data.binding.draftId -ceq $draftHash -or @($data.binding.scenarios).Count -ne 2) {
        throw 'Incomplete or mismatched D6 review'
    }
    foreach ($flag in @('cohortCommissioned','actualInferenceRequested','generatedSourceExecuted','executionEnabled','coverageApproved','runtimeQualified','productAccepted','generationAdmissionEnabled')) {
        if ($data.$flag -ne $false) { throw "Unsafe or incomplete D6 flag: $flag" }
    }
    if ((Hash $D5Evidence) -cne $d5Hash -or (Hash $DraftReport) -cne $draftFileHash -or (Hash $RepairReport) -cne $repairHash) { throw 'Historical input changed' }
    $state['bindingSha256'] = $data.bindingSha256
    $state['privateReview'] = $report
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_CONTRACT_AWARE_PREPARATION_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private review: $report"
    Write-Host "Review binding SHA256: $($data.bindingSha256)"
    Write-Host 'Generation admission: DISABLED; this is NOT a commissioning authorization.'
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_CONTRACT_AWARE_PREPARATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Read-Json $report | Select-Object commit,stage,failureType,failureMessage | Format-List
        Write-Host "Private review: $report"
    }
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
