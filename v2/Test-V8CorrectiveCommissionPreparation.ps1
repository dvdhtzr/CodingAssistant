# D11 commissioning preparation: model-free orchestration and mapping controls only.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$D11PreparationEvidence,
    [string]$D11ScopedEvidence,
    [string]$D11FrozenEvidence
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
# Exact D11 commissioning preparation delta after accepted frozen controls.
$baseline = 'b47de1e94a96cb994a352cbfb04bd33a03777ea9'
$scopedCommit = 'c3209f242ec4f1eb654ec31ada8cda30b6ae9350'
$foundation = 'efb8445b331f9c93b58f21aeaa52b98dc466bf6d'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/Test-V8CorrectiveCommissionPreparation.ps1',
    'v2/tests/CodingAssistant.Host.Tests/D11CommissionPreparation.cs',
    'v2/tests/CodingAssistant.Host.Tests/D11ScopedAdapterTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D11FrozenDiagnosticControls.cs'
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
if (!$D11PreparationEvidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectivePreparationValidation') -Filter 'd11-preparation-validation.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $foundation -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq 'V8_D11_PREPARATION_FOUNDATION_PASS'
        })
    if ($matches.Count -ne 1) { throw 'Expected one exact accepted D11 preparation report; specify -D11PreparationEvidence if ambiguous' }
    $D11PreparationEvidence = $matches[0].FullName
}
$D11PreparationEvidence = (Get-Item -LiteralPath $D11PreparationEvidence).FullName
$preparation = Read-Json $D11PreparationEvidence
if ($preparation.commit -cne $foundation -or $preparation.status -cne 'Passed' -or $preparation.marker -cne 'V8_D11_PREPARATION_FOUNDATION_PASS') { throw 'Exact accepted D11 foundation required' }
$preparationHash = Hash $D11PreparationEvidence
$preparationReview = (Get-Item -LiteralPath $preparation.privateReview).FullName
$preparationReviewHash = Hash $preparationReview
if (!$D11ScopedEvidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveScopedValidation') -Filter 'd11-scoped-validation.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $scopedCommit -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq 'V8_D11_SCOPED_ADAPTER_PASS'
        })
    if ($matches.Count -ne 1) { throw 'Expected one exact accepted D11 scoped report; specify -D11ScopedEvidence if ambiguous' }
    $D11ScopedEvidence = $matches[0].FullName
}
$D11ScopedEvidence = (Get-Item -LiteralPath $D11ScopedEvidence).FullName
$scoped = Read-Json $D11ScopedEvidence
if ($scoped.commit -cne $scopedCommit -or $scoped.status -cne 'Passed' -or $scoped.marker -cne 'V8_D11_SCOPED_ADAPTER_PASS') { throw 'Exact accepted D11 scoped adapter required' }
$scopedHash = Hash $D11ScopedEvidence
$scopedReview = (Get-Item -LiteralPath $scoped.privateReview).FullName
$scopedReviewHash = Hash $scopedReview
$scopedData = Read-Json $scopedReview
if ($scopedData.binding.preparationValidationSha256 -cne $preparationHash -or
    $scopedData.binding.preparationReportSha256 -cne $preparationReviewHash -or
    $scopedData.bindingSha256 -cne $scoped.bindingSha256) { throw 'Accepted scoped and foundation evidence mismatch' }
if (!$D11FrozenEvidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveFrozenControls') -Filter 'd11-frozen-validation.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq $baseline -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq 'V8_D11_FROZEN_CONTROLS_PASS'
        })
    if ($matches.Count -ne 1) { throw 'Expected one exact accepted D11 frozen report; specify -D11FrozenEvidence if ambiguous' }
    $D11FrozenEvidence = $matches[0].FullName
}
$D11FrozenEvidence = (Get-Item -LiteralPath $D11FrozenEvidence).FullName
$frozen = Read-Json $D11FrozenEvidence
if ($frozen.commit -cne $baseline -or $frozen.status -cne 'Passed' -or $frozen.marker -cne 'V8_D11_FROZEN_CONTROLS_PASS' -or
    $frozen.acceptedScopedEvidenceSha256 -cne $scopedHash -or $frozen.acceptedScopedReviewSha256 -cne $scopedReviewHash) { throw 'Exact accepted frozen controls and scoped evidence required' }
$frozenHash = Hash $D11FrozenEvidence
$frozenReview = (Get-Item -LiteralPath $frozen.privateReview).FullName
$frozenReviewHash = Hash $frozenReview
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveCommissionPreparation') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd11-scoped-preparation.json'
$commissionReport = Join-Path (Join-Path $out 'commission-review') 'd11-commission-preparation.json'
$state = [ordered]@{commit=$ExpectedCommit; acceptedFrozenCommit=$baseline; acceptedFrozenEvidenceSha256=$frozenHash; acceptedFrozenReviewSha256=$frozenReviewHash; acceptedScopedCommit=$scopedCommit; acceptedScopedEvidenceSha256=$scopedHash; acceptedScopedReviewSha256=$scopedReviewHash; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); mode='ModelFree'; actualInferenceRequested=$false; cohortCommissioned=$false; generatedSourceExecuted=$false; schemaChange=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd11-commission-preparation-validation.json') -Encoding UTF8 }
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
    RunStage 'scoped-adapter' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_scoped','--output','Detailed','--no-progress','--no-ansi')
    foreach ($test in @('D11_scoped_claim_refuses_tampering_and_replay','D11_scoped_initial_dispatch_is_exact_and_negative_waits_for_positive','D11_scoped_repair_reuses_exact_lineage_and_refuses_excess_or_revoked_authority')) {
        if (!(Select-String -LiteralPath (Join-Path $out 'scoped-adapter.stdout.txt') -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'(?:\s*\(|\()') -Quiet)) { throw "Missing passing test: $test" }
    }
    RunStage 'role-pin-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_commission_role_pins_refuse_wrong_purpose_model_digest_and_stale_environment','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'role-pin-controls.stdout.txt') -Pattern '^\s*passed .*\.D11_commission_role_pins_refuse_wrong_purpose_model_digest_and_stale_environment(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit role pin control pass' }
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $values = @{
        CA_V8_D11_SCOPED_PREPARE = '1'
        CA_V8_D11_PREPARATION_EVIDENCE = $D11PreparationEvidence
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
        CA_V8_REPORT = $report
    }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage 'owner-read-only-scoped-preparation' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_owner_read_only_scoped_binding','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'owner-read-only-scoped-preparation.stdout.txt') -Pattern '^\s*passed .*\.D11_owner_read_only_scoped_binding(?:\s*\(|\()' -Quiet)) {
        throw 'Missing explicit passing scoped owner preparation test'
    }
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing refreshed D11 scoped private report' }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.version -cne 'v8-corrective-qualification-d11-v1' -or
        $data.phase -cne 'Prepare' -or $data.stage -cne 'AwaitingSeparateCommissioningImplementationAndAuthorization' -or $data.passed -ne $true -or
        $data.historicalEvidenceReadbackPassed -ne $true -or $data.environmentalPreflightPassed -ne $true -or
        $data.binding.preparationValidationSha256 -cne $preparationHash -or $data.binding.preparationReportSha256 -cne $preparationReviewHash -or
        $data.bindingSha256 -cnotmatch '^[a-f0-9]{64}$') { throw 'Incomplete or mismatched D11 scoped preparation' }
    foreach ($flag in @('cohortCommissioned','actualInferenceRequested','generatedSourceExecuted','executionEnabled','coverageApproved','runtimeQualified','productAccepted','generationAdmissionEnabled','correctiveAdmissionEnabled')) {
        if ($data.$flag -ne $false) { throw "Unsafe or incomplete D11 flag: $flag" }
    }
    if ((Hash $D11PreparationEvidence) -cne $preparationHash -or (Hash $preparationReview) -cne $preparationReviewHash) { throw 'Accepted preparation changed' }
    if ((Hash $D11ScopedEvidence) -cne $scopedHash -or (Hash $scopedReview) -cne $scopedReviewHash) { throw 'Accepted scoped evidence changed' }
    $controlDirectory = Join-Path $out 'scripted-controls'
    $controlValues = @{
        CA_V8_D11_FROZEN_CONTROL = '1'
        CA_V8_D11_MAPPING_CONTROL = '1'
        CA_V8_D11_SCOPED_EVIDENCE = $D11ScopedEvidence
        CA_V8_D11_CONTROL_DIRECTORY = $controlDirectory
        CA_V8_REPO = $root
    }
    try {
        foreach ($key in $controlValues.Keys) { [Environment]::SetEnvironmentVariable($key,$controlValues[$key],'Process') }
        RunStage 'frozen-diagnostic-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_frozen_diagnostic_to_negative_model_free','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $controlValues.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    $passed = @(Select-String -LiteralPath (Join-Path $out 'frozen-diagnostic-controls.stdout.txt') -Pattern '^\s*passed .*\.D11_frozen_diagnostic_to_negative_model_free\(')
    if ($passed.Count -ne 4) { throw "Expected four explicit frozen diagnostic control passes; found $($passed.Count)" }
    foreach ($name in @('clean','corrected','tampered-files','tampered-database')) {
        $case = Join-Path $controlDirectory $name
        if (!(Test-Path -LiteralPath (Join-Path $case 'positive.complete.json'))) { throw "Missing fixture positive completion: $name" }
        $negativeComplete = Test-Path -LiteralPath (Join-Path $case 'negative-history-persistence.complete.json')
        if ($negativeComplete -ne ($name -in @('clean','corrected'))) { throw "Unexpected negative completion: $name" }
        if ($name -like 'tampered-*' -and (Test-Path -LiteralPath (Join-Path $case 'negative-history-persistence.host-admission'))) { throw "Tampering admitted negative: $name" }
    }
    $corrected = Join-Path $controlDirectory 'corrected'
    if (!(Test-Path -LiteralPath (Join-Path $corrected 'positive.repair-1'))) { throw 'Missing corrected child slot' }
    $diagnostics = @(Get-ChildItem -LiteralPath $corrected -Filter 'positive.*.diagnostic.json' -File)
    if ($diagnostics.Count -ne 2) { throw 'Expected distinct rejected-root and corrected-child diagnostics' }
    $dispositions = @($diagnostics | ForEach-Object { (Read-Json $_.FullName).disposition })
    if ('SOURCE_CONTRACT_VIOLATIONS' -cnotin $dispositions -or 'NO_KNOWN_SOURCE_CONTRACT_VIOLATIONS' -cnotin $dispositions) { throw 'Missing expected diagnostic dispositions' }
    if ((Hash $D11PreparationEvidence) -cne $preparationHash -or (Hash $preparationReview) -cne $preparationReviewHash -or
        (Hash $D11ScopedEvidence) -cne $scopedHash -or (Hash $scopedReview) -cne $scopedReviewHash) { throw 'Historical validation evidence changed' }
    $commissionValues = @{
        CA_V8_D11_COMMISSION_PREPARE = '1'
        CA_V8_D11_FROZEN_EVIDENCE = $D11FrozenEvidence
        CA_V8_D11_REFRESHED_SCOPED = $report
        CA_V8_D11_CONTROL_DIRECTORY = $controlDirectory
        CA_V8_D11_COMMISSION_REPORT = $commissionReport
        CA_V8_COMMIT = $ExpectedCommit
    }
    try {
        foreach ($key in $commissionValues.Keys) { [Environment]::SetEnvironmentVariable($key,$commissionValues[$key],'Process') }
        RunStage 'owner-read-only-commission-preparation' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_owner_read_only_commission_preparation','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $commissionValues.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'owner-read-only-commission-preparation.stdout.txt') -Pattern '^\s*passed .*\.D11_owner_read_only_commission_preparation(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit commission preparation pass' }
    $commission = Read-Json $commissionReport
    if ($commission.commit -cne $ExpectedCommit -or $commission.stage -cne 'AwaitingExactLiveCommissionEntryPointAndAuthorization' -or
        $commission.passed -ne $true -or $commission.roleMetadataPinned -ne $true -or $commission.scriptedControlsOnly -ne $true -or
        $commission.binding.acceptedFrozenValidationSha256 -cne $frozenHash -or $commission.binding.acceptedFrozenReviewSha256 -cne $frozenReviewHash -or
        $commission.binding.refreshedScopedReviewSha256 -cne (Hash $report) -or $commission.bindingSha256 -cnotmatch '^[a-f0-9]{64}
    $state['controlDirectory'] = $controlDirectory
    $state['bindingSha256'] = $commission.bindingSha256
    $state['privateReview'] = $commissionReport
    $state['refreshedScopedReview'] = $report
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_D11_COMMISSION_PREPARATION_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private review: $commissionReport"
    Write-Host "Commission preparation binding SHA256: $($commission.bindingSha256)"
    Write-Host 'Scripted fixture evidence only; no actual-model commissioning or runtime execution authorized.'
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_D11_COMMISSION_PREPARATION_FAIL'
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
) { throw 'Incomplete or mismatched commissioning preparation' }
    foreach ($flag in @('actualInferenceRequested','cohortCommissioned','generatedSourceExecuted','executionEnabled','coverageApproved','runtimeQualified','productAccepted','generationAdmissionEnabled','correctiveAdmissionEnabled')) {
        if ($commission.$flag -ne $false) { throw "Unsafe commissioning flag: $flag" }
    }
    if ((Hash $D11FrozenEvidence) -cne $frozenHash -or (Hash $frozenReview) -cne $frozenReviewHash -or
        (Hash $D11ScopedEvidence) -cne $scopedHash -or (Hash $scopedReview) -cne $scopedReviewHash -or
        (Hash $D11PreparationEvidence) -cne $preparationHash -or (Hash $preparationReview) -cne $preparationReviewHash) { throw 'Historical validation evidence changed' }
    $state['frozenDiagnosticControlsPassed'] = $true
    $state['rolePinControlsPassed'] = $true
    $state['scriptedOrchestrationAndMappingControlsPassed'] = $true
    $state['controlDirectory'] = $controlDirectory
    $state['bindingSha256'] = $data.bindingSha256
    $state['privateReview'] = $report
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_D11_FROZEN_CONTROLS_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private review: $report"
    Write-Host "Review binding SHA256: $($data.bindingSha256)"
    Write-Host 'Scripted fixture evidence only; no actual-model commissioning or runtime execution authorized.'
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_D11_FROZEN_CONTROLS_FAIL'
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
