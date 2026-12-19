# D12 delegated investigation: Prepare is model-free; Investigate needs separate exact owner authority.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidateSet('Prepare','Investigate')][string]$Phase = 'Prepare',
    [string]$Authorization,
    [string]$PreparationValidation,
    [string]$FailureValidation,
    [string]$D11PreparationEvidence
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
$baseline = '8610add7936d137fcb72b470364e0f95c4282b2a'
$commissionCommit = '787022db76e2bd43a6f33db9042f6db9deef7950'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/Test-V8D12Investigation.ps1',
    'v2/tests/CodingAssistant.Host.Tests/D12InvestigationTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -ne 0 -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count -ne 0) { throw 'D12 investigation delta is not exact' }
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' })
if ($optIns.Count -gt 0) { throw "Clear existing qualification overrides: $($optIns.Name -join ', ')" }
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
    $commissionData.bindingSha256 -cne $binding -or $commissionData.commit -cne $commissionCommit -or
    $previewData.status -cne 'Passed' -or $previewData.marker -cne 'V8_D11_LIVE_ADAPTER_PASS' -or
    $previewData.bindingSha256 -cne $binding -or $previewData.commit -cne $commissionCommit) { throw 'Accepted commission or preview mismatch' }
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
$qa = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11RetainedCoverage\cbeeba1f65bb-68aa71ded3294dc0bdd5fe84757030dd\d11-retained-coverage-validation.json'
$qaData = Read-Json $qa
if ($qaData.commit -cne 'cbeeba1f65bbdc8f25037b0b364c5af22c88ce89' -or $qaData.status -cne 'Passed' -or
    $qaData.marker -cne 'V8_D11_INDEPENDENT_QA_PASS' -or
    $qaData.bindingSha256 -cne 'c3fb8674f35179aeca025ff101aa8512404f58716905c5a8dd8e0446bea227c6' -or
    $qaData.reportSha256 -cne (Hash $qaData.privateReview)) { throw 'Accepted QA evidence mismatch' }
$inputs += @($qa,$qaData.privateReview)
$integration = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11CoverageIntegration\68fe1345596b-4587e9c97d69488c9294e359bafe0c3b\d11-coverage-integration-validation.json'
$integrationData = Read-Json $integration
if ($integrationData.commit -cne '68fe1345596bc7590d248b20aae4112661307960' -or $integrationData.status -cne 'Passed' -or
    $integrationData.marker -cne 'V8_D11_COVERAGE_INTEGRATION_PASS' -or
    $integrationData.reportSha256 -cne (Hash $integrationData.privateReview)) { throw 'Accepted integration evidence mismatch' }
$inputs += @($integration,$integrationData.privateReview)
$readinessMatches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11NativeReadiness') -Filter 'd11-native-readiness-validation.json' -Recurse -File |
    Where-Object {
        $data = Read-Json $_.FullName
        $data.commit -ceq '07d6f59c338871b622f0db2e8036f8f45cc06d44' -and $data.status -ceq 'Passed' -and $data.marker -ceq 'V8_D11_NATIVE_READINESS_PASS'
    })
if ($readinessMatches.Count -ne 1) { throw 'Expected one accepted native readiness validation' }
$readiness = $readinessMatches[0].FullName
$ready = Read-Json $readiness
if ($ready.reportSha256 -cne (Hash $ready.privateReview)) { throw 'Readiness report hash mismatch' }
$inputs += @($readiness,$ready.privateReview)
$ownerRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11PositiveOwnerSession'
$failedRuntime = Join-Path $ownerRoot 'babaf839c0c0-05bd16004dc64b4aad05beaccf6925f7\d11-positive-owner-validation.json'
$failure = Read-Json $failedRuntime
if ($failure.commit -cne 'babaf839c0c0a2ea55acb16dee5bfe7f7ace2bfb' -or $failure.phase -cne 'Live' -or $failure.status -cne 'Failed' -or
    $failure.marker -cne 'V8_D11_POSITIVE_RUNTIME_ATTEMPT_FAIL' -or $failure.generatedSourceExecuted -ne $true) { throw 'Wrong retained failure' }
$preparedMatches = @(Get-ChildItem -LiteralPath $ownerRoot -Filter 'd11-positive-owner-validation.json' -Recurse -File |
    Where-Object {
        $data = Read-Json $_.FullName
        $data.commit -ceq 'babaf839c0c0a2ea55acb16dee5bfe7f7ace2bfb' -and $data.phase -ceq 'Prepare' -and $data.status -ceq 'Passed' -and
            $data.marker -ceq 'V8_D11_POSITIVE_OWNER_PREPARATION_PASS'
    })
if ($preparedMatches.Count -ne 1) { throw 'Expected one accepted positive preparation report' }
$preparedPath = $preparedMatches[0].FullName
$prepared = Read-Json $preparedPath
if ($prepared.reportSha256 -cne (Hash $prepared.privateReview)) { throw 'Preparation report hash mismatch' }
$inputs += @($failedRuntime,(Join-Path (Split-Path -Parent $failedRuntime) 'private-review\d11-positive-owner.json'),$preparedPath,$prepared.privateReview)
$failureRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12RuntimeFailure'
if ($FailureValidation) {
    $selected = Get-Item -LiteralPath $FailureValidation
    if ($selected.PSIsContainer -or $selected.Name -cne 'd12-runtime-failure-validation.json' -or
        !$selected.FullName.StartsWith(([IO.Path]::GetFullPath($failureRoot).TrimEnd('\')+'\'),[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Explicit D12 validation must be a retained runtime failure validation file'
    }
    $failureValidation = $selected.FullName
} else {
    $accepted = @(Get-ChildItem -LiteralPath $failureRoot -Filter 'd12-runtime-failure-validation.json' -Recurse -File |
        Where-Object {
            $data = Read-Json $_.FullName
            $data.commit -ceq $baseline -and $data.status -ceq 'Passed' -and $data.marker -ceq 'V8_D12_RUNTIME_FAILURE_READBACK_PASS'
        })
    if ($accepted.Count -ne 1) {
        Write-Host "Matching D12 runtime failure validations: $($accepted.Count)"
        $accepted | Select-Object -ExpandProperty FullName | Write-Host
        throw 'Expected one accepted D12 runtime failure validation; use -FailureValidation to select an exact retained report'
    }
    $failureValidation = $accepted[0].FullName
}
$failureData = Read-Json $failureValidation
if ($failureData.commit -cne $baseline -or $failureData.status -cne 'Passed' -or
    $failureData.marker -cne 'V8_D12_RUNTIME_FAILURE_READBACK_PASS' -or
    $failureData.bindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
    $failureData.reportSha256 -cne (Hash $failureData.privateReview)) { throw 'D12 failure validation or report hash mismatch' }
$inputs += @($failureValidation,$failureData.privateReview)
Write-Host "Selected D12 failure validation: $failureValidation"
Write-Host "D12 failure binding: $($failureData.bindingSha256)"
Write-Host "D12 failure report SHA256: $($failureData.reportSha256)"
$ledger = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveCohort\6630da078ed609a1b899726fe4f553ca5f38720ed309cd7b2acd59e2eb098a10-host-d12-investigation'
if (Test-Path -LiteralPath $ledger) { throw 'Existing D12 investigation ledger requires readback; never replay' }
if ($Phase -ceq 'Prepare' -and ($Authorization -or $PreparationValidation)) { throw 'Prepare accepts no actual investigation authority' }
if ($Phase -ceq 'Investigate') {
    if (!$PreparationValidation -or !$Authorization) { throw 'Separate owner authorization and accepted preparation required' }
    $PreparationValidation = (Get-Item -LiteralPath $PreparationValidation).FullName
    $prep = Read-Json $PreparationValidation
    if ($prep.commit -cne $ExpectedCommit -or $prep.status -cne 'Passed' -or $prep.marker -cne 'V8_D12_INVESTIGATION_PREPARATION_PASS' -or
        $prep.reportSha256 -cne (Hash $prep.privateReview) -or $Authorization -cne ('AUTHORIZE D12 INVESTIGATION '+$prep.bindingSha256)) { throw 'Wrong exact investigation authorization' }
    $inputs += @($PreparationValidation,$prep.privateReview)
}
$inputHashes = @{}
foreach ($file in $inputs) { $inputHashes[$file] = Hash $file }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12Investigation') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd12-investigation.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; phase=$Phase; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; generatedSourceExecuted=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd12-investigation-validation.json') -Encoding UTF8 }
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
        RunStage 'investigation-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_investigation_invocation_is_bound_bounded_and_no_source_write','--output','Detailed','--no-progress','--no-ansi')
        if (!(Select-String -LiteralPath (Join-Path $out 'investigation-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_investigation_invocation_is_bound_bounded_and_no_source_write(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit investigation controls pass' }
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
        RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    }
    $values = @{
        CA_V8_D12_INVESTIGATE = '1'
        CA_V8_D12_INVESTIGATION_PHASE = $Phase
        CA_V8_D11_RETAINED_COMMISSION_VALIDATION = $commission
        CA_V8_D11_RETAINED_PREVIEW_VALIDATION = $preview
        CA_V8_D11_PREPARATION_EVIDENCE = $D11PreparationEvidence
        CA_V8_D11_QA_VALIDATION = $qa
        CA_V8_D11_INTEGRATION_VALIDATION = $integration
        CA_V8_D12_FAILURE_VALIDATION = $failureValidation
        CA_V8_D12_INVESTIGATION_REPORT = $report
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
    }
    if ($Phase -ceq 'Investigate') {
        $values['CA_V8_D12_INVESTIGATION_AUTHORIZATION'] = $Authorization
        $values['CA_V8_D12_INVESTIGATION_PREPARED_VALIDATION'] = $PreparationValidation
    }
    $stage = if ($Phase -ceq 'Prepare') { 'owner-investigation-preparation' } else { 'exact-actual-investigation-only' }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage $stage @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_prepare_or_authorized_investigation_only','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out ($stage+'.stdout.txt')) -Pattern '^\s*passed .*\.D12_prepare_or_authorized_investigation_only(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit investigation pass' }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.phase -cne $Phase -or $data.passed -ne $true -or
        $data.investigationConfirmation -cne ('AUTHORIZE D12 INVESTIGATION '+$data.bindingSha256) -or
        $data.maximumCorrectiveChildren -ne 2) { throw 'Incomplete investigation report' }
    foreach ($flag in @('sourceRegenerated','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
        if ($data.$flag -ne $false) { throw "Unexpected authority flag: $flag" }
    }
    if ($Phase -ceq 'Prepare') {
        if ($data.stage -cne 'AwaitingExactActualInvestigationAuthorization' -or $data.actualInferenceRequested -ne $false -or (Test-Path -LiteralPath $ledger)) { throw 'Preparation admitted live work' }
        $state.marker = 'V8_D12_INVESTIGATION_PREPARATION_PASS'
    } else {
        if ($data.bindingSha256 -cne $prep.bindingSha256 -or $data.actualInferenceRequested -ne $true -or
            $data.stage -cnotin @('AwaitingSeparateExactRepairAuthorization','InvestigationEscalated')) { throw 'Unexpected actual investigation state' }
        $state.actualInferenceRequested = $true
        $state.marker = if ($data.stage -ceq 'InvestigationEscalated') { 'V8_D12_INVESTIGATION_ESCALATED' } else { 'V8_D12_ACTUAL_INVESTIGATION_PASS' }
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
    $data | Select-Object stage,bindingSha256,investigationConfirmation,actualInferenceRequested,repairAuthorized,maximumCorrectiveChildren | Format-List
} catch {
    $state.status = 'Failed'
    $state.marker = if ($Phase -ceq 'Prepare') { 'V8_D12_INVESTIGATION_PREPARATION_FAIL' } else { 'V8_D12_ACTUAL_INVESTIGATION_FAIL' }
    $state.error = $_.Exception.Message
    if (Test-Path -LiteralPath $report) {
        $data = Read-Json $report
        $state.actualInferenceRequested = $data.actualInferenceRequested
        $data | Select-Object stage,passed,actualInferenceRequested | Format-List
    } elseif ($Phase -ceq 'Investigate') { $state.actualInferenceRequested = $null }
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    if (Test-Path -LiteralPath $ledger) { Write-Warning 'Do not replay consumed investigation authority; read back durable ledger.' }
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
