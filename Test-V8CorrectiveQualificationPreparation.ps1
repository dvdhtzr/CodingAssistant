# D11 preparation foundation only; no commissioning or corrective admission.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$D5Evidence,
    [string]$D6Evidence,
    [string]$D7Evidence,
    [string]$D8Report,
    [string]$DraftReport,
    [string]$RepairReport,
    [string]$D10Evidence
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
# Exact D11 preparation-only scope.
$baseline = '071f7a5da126f8268d4381eeeb6b90ec596e1f8b'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/Test-V8CorrectiveQualificationPreparation.ps1',
    'v2/tests/CodingAssistant.Host.Tests/D11CorrectivePreparationTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
$unexpected = @($changed | Where-Object { $_ -cnotin $allowed })
$missing = @($allowed | Where-Object { $_ -cnotin $changed })
if ($unexpected.Count -gt 0 -or $missing.Count -gt 0) {
    throw "D11 scope mismatch: unexpected [$($unexpected -join ', ')]; missing [$($missing -join ', ')]"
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
$d6Commit = '10045312005a30b3f372dba8bf181a1920673dd1'
if (!$D6Evidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ContractAwarePreparation') -Filter 'd6-validation-evidence.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $d6Commit -and $candidate.marker -ceq 'V8_CONTRACT_AWARE_PREPARATION_PASS' -and $candidate.status -ceq 'Passed'
        })
    if ($matches.Count -ne 1) { throw 'Expected one exact D6 passing report; specify -D6Evidence if ambiguous' }
    $D6Evidence = $matches[0].FullName
}
$D6Evidence = (Get-Item -LiteralPath $D6Evidence).FullName
$d6 = Read-Json $D6Evidence
if ($d6.commit -cne $d6Commit -or $d6.marker -cne 'V8_CONTRACT_AWARE_PREPARATION_PASS' -or $d6.status -cne 'Passed') { throw 'Exact D6 pass required' }
$D6Review = (Get-Item -LiteralPath $d6.privateReview).FullName
$d6Hash = Hash $D6Evidence
$d6ReviewHash = Hash $D6Review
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
# Find the exact consumed D7 preview and validation; do not choose a merely latest report.
$d7Commit = 'ffd59508176b60f68bffe40095638056eca684bd'
$cohortRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ContractAwareCohort'
$ledgerMatches = @(Get-ChildItem -LiteralPath $cohortRoot -Directory | Where-Object {
    $_.Name -cmatch '^[a-f0-9]{64}$' -and (Test-Path -LiteralPath (Join-Path $_.FullName 'commission.claim')) -and
    (Test-Path -LiteralPath (Join-Path $_.FullName 'validated-preview.json'))
})
if ($ledgerMatches.Count -ne 1) { throw 'Expected exactly one consumed D8 ledger; do not modify existing evidence' }
$d8Ledger = $ledgerMatches[0].FullName
$successorLedger = Join-Path $cohortRoot ($ledgerMatches[0].Name + '-d9-successor')
if (!(Test-Path -LiteralPath (Join-Path $successorLedger 'commission.claim'))) { throw 'Consumed D9 claim required' }
$claimPath = Join-Path $d8Ledger 'commission.claim'
$validatedPath = Join-Path $d8Ledger 'validated-preview.json'
$claimHash = Hash $claimPath
$validatedHash = Hash $validatedPath
$claim = Read-Json $claimPath
$validated = Read-Json $validatedPath
if ($claim.binding.commit -cne $d7Commit -or $claim.binding.preparation.modelPins.serverVersion -cne '0.40.18') {
    throw 'Exact consumed D8 claim required'
}
if (!$D7Evidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ContractAwareCommissioningValidation') -Filter 'd7-validation-evidence.json' -Recurse -File |
        Where-Object { (Hash $_.FullName) -ceq $validated.validationSha256 })
    if ($matches.Count -ne 1) { throw 'Expected one exact consumed D7 validation; specify -D7Evidence if ambiguous' }
    $D7Evidence = $matches[0].FullName
}
$D7Evidence = (Get-Item -LiteralPath $D7Evidence).FullName
$d7 = Read-Json $D7Evidence
if ((Hash $D7Evidence) -cne $validated.validationSha256 -or $d7.commit -cne $d7Commit -or
    $d7.status -cne 'Passed' -or $d7.marker -cne 'V8_CONTRACT_AWARE_COMMISSIONING_PASS') { throw 'D7 evidence mismatch' }
$D7Preview = (Get-Item -LiteralPath $d7.privateReview).FullName
if ((Hash $D7Preview) -cne $validated.previewSha256) { throw 'D7 preview mismatch' }
$d7Hash = Hash $D7Evidence
$d7PreviewHash = Hash $D7Preview
if (!$D8Report) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D7Commissioning') -Filter 'd7-commission.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $d7Commit -and $candidate.phase -ceq 'Commission' -and
            $candidate.stage -ceq 'ModelPins' -and $candidate.bindingSha256 -ceq $d7.bindingSha256 -and
            $candidate.passed -eq $false
        })
    if ($matches.Count -ne 1) { throw 'Expected one exact D8 failed report; specify -D8Report if ambiguous' }
    $D8Report = $matches[0].FullName
}
$D8Report = (Get-Item -LiteralPath $D8Report).FullName
$d8Hash = Hash $D8Report
$d10Commit = '49205c9233cfb7689c9e9c67000c51ea5cfdc01c'
if (!$D10Evidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-SourceQualityConvergence') -Filter 'd10-validation-evidence.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $d10Commit -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq 'V8_SOURCE_QUALITY_CONVERGENCE_PASS'
        })
    if ($matches.Count -ne 1) { throw 'Expected one exact D10 passing report; specify -D10Evidence if ambiguous' }
    $D10Evidence = $matches[0].FullName
}
$D10Evidence = (Get-Item -LiteralPath $D10Evidence).FullName
$d10Hash = Hash $D10Evidence
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectivePreparationValidation') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd11-preparation.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); mode='ModelFree'; actualInferenceRequested=$false; cohortCommissioned=$false; generatedSourceExecuted=$false; schemaChange=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd11-preparation-validation.json') -Encoding UTF8 }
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
    RunStage 'corrective-preparation' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_preparation','--output','Detailed','--no-progress','--no-ansi')
    foreach ($test in @('D11_preparation_preserves_oracle_and_distinct_identities','D11_preparation_binding_refuses_tampering_and_budget_expansion')) {
        if (!(Select-String -LiteralPath (Join-Path $out 'corrective-preparation.stdout.txt') -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'(?:\s*\(|\()') -Quiet)) { throw "Missing passing test: $test" }
    }
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $values = @{
        CA_V8_D11_PREPARE = '1'
        CA_V8_D10_EVIDENCE = $D10Evidence
        CA_V8_D7_EVIDENCE = $D7Evidence
        CA_V8_D7_PREVIEW = $D7Preview
        CA_V8_D8_REPORT = $D8Report
        CA_V8_D6_EVIDENCE = $D6Evidence
        CA_V8_D6_REVIEW = $D6Review
        CA_V8_BOUNDED_DRAFT = $DraftReport
        CA_V8_BOUNDED_REPAIR = $RepairReport
        CA_V8_D5_EVIDENCE = $D5Evidence
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
        CA_V8_REPORT = $report
    }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage 'owner-read-only-corrective-preparation' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_owner_read_only_preparation','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'owner-read-only-corrective-preparation.stdout.txt') -Pattern '^\s*passed .*\.D11_owner_read_only_preparation(?:\s*\(|\()' -Quiet)) {
        throw 'Missing explicit passing owner preparation test'
    }
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing D11 private report' }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.version -cne 'v8-corrective-qualification-d11-v1' -or
        $data.phase -cne 'Prepare' -or $data.stage -cne 'AwaitingScopedAdapterImplementation' -or $data.passed -ne $true -or
        $data.binding.d10EvidenceSha256 -cne $d10Hash -or $data.bindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $data.binding.maximumPositiveCorrectiveAdmissions -ne 2 -or $data.binding.maximumNegativeCorrectiveAdmissions -ne 0) {
        throw 'Incomplete or mismatched D11 preparation'
    }
    foreach ($flag in @('cohortCommissioned','actualInferenceRequested','generatedSourceExecuted','executionEnabled','coverageApproved','runtimeQualified','productAccepted','generationAdmissionEnabled','correctiveAdmissionEnabled')) {
        if ($data.$flag -ne $false) { throw "Unsafe or incomplete D11 flag: $flag" }
    }
    if ((Hash $D10Evidence) -cne $d10Hash -or (Hash $D5Evidence) -cne $d5Hash -or (Hash $DraftReport) -cne $draftFileHash -or (Hash $RepairReport) -cne $repairHash -or
        (Hash $D6Evidence) -cne $d6Hash -or (Hash $D6Review) -cne $d6ReviewHash -or
        (Hash $D7Evidence) -cne $d7Hash -or (Hash $D7Preview) -cne $d7PreviewHash -or (Hash $D8Report) -cne $d8Hash -or
        (Hash $claimPath) -cne $claimHash -or (Hash $validatedPath) -cne $validatedHash) { throw 'Historical input changed' }
    $state['bindingSha256'] = $data.bindingSha256
    $state['privateReview'] = $report
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_D11_PREPARATION_FOUNDATION_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private review: $report"
    Write-Host "Review binding SHA256: $($data.bindingSha256)"
    Write-Host 'Preparation foundation only; scoped adapter and commissioning remain disabled.'
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_D11_PREPARATION_FOUNDATION_FAIL'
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
