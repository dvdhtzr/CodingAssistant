# D11 exact live source-only adapter. Default is model-free Prepare.
# Commission is a separate opt-in, exact review + owner confirmation only.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidateSet('Prepare','Commission')][string]$Phase = 'Prepare',
    [string]$D11PreparationEvidence,
    [string]$D11FrozenEvidence,
    [string]$D11CommissionPreparationEvidence,
    [string]$LiveValidationEvidence,
    [string]$Confirmation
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
$baseline = '73cda2616c2144a63c89312d4b5f98922dd93279'
$foundation = 'efb8445b331f9c93b58f21aeaa52b98dc466bf6d'
$frozenCommit = 'b47de1e94a96cb994a352cbfb04bd33a03777ea9'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/Test-V8CorrectiveLiveAdapter.ps1',
    'v2/tests/CodingAssistant.Host.Tests/D11CommissionPreparation.cs',
    'v2/tests/CodingAssistant.Host.Tests/D11ScopedAdapterTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D11LiveCommission.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
$unexpected = @($changed | Where-Object { $_ -cnotin $allowed })
$missing = @($allowed | Where-Object { $_ -cnotin $changed })
if ($unexpected.Count -gt 0 -or $missing.Count -gt 0) {
    throw "D11 live adapter scope mismatch: unexpected [$($unexpected -join ', ')]; missing [$($missing -join ', ')]"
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
function Accepted([string]$InputPath,[string]$Directory,[string]$File,[string]$Commit,[string]$Marker) {
    if (!$InputPath) {
        $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA $Directory) -Filter $File -Recurse -File |
            Where-Object {
                $candidate = Read-Json $_.FullName
                $candidate.commit -ceq $Commit -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq $Marker
            })
        if ($matches.Count -ne 1) { throw "Expected one exact accepted $Marker report; provide the explicit evidence path if ambiguous." }
        $InputPath = $matches[0].FullName
    }
    $path = (Get-Item -LiteralPath $InputPath).FullName
    $evidence = Read-Json $path
    if ($evidence.commit -cne $Commit -or $evidence.status -cne 'Passed' -or $evidence.marker -cne $Marker) {
        throw "Exact accepted $Marker required."
    }
    $path
}
$D11PreparationEvidence = Accepted $D11PreparationEvidence 'CodingAssistant-V8-CorrectivePreparationValidation' 'd11-preparation-validation.json' $foundation 'V8_D11_PREPARATION_FOUNDATION_PASS'
$D11FrozenEvidence = Accepted $D11FrozenEvidence 'CodingAssistant-V8-CorrectiveFrozenControls' 'd11-frozen-validation.json' $frozenCommit 'V8_D11_FROZEN_CONTROLS_PASS'
$D11CommissionPreparationEvidence = Accepted $D11CommissionPreparationEvidence 'CodingAssistant-V8-CorrectiveCommissionPreparation' 'd11-commission-preparation-validation.json' $baseline 'V8_D11_COMMISSION_PREPARATION_PASS'
$inputs = @($D11PreparationEvidence,$D11FrozenEvidence,$D11CommissionPreparationEvidence)
if ($Phase -ceq 'Prepare') {
    if ($LiveValidationEvidence -or $Confirmation) { throw 'Prepare must not receive live authorization.' }
} else {
    if (!$LiveValidationEvidence -or !$Confirmation) { throw 'Explicit accepted live validation and exact owner confirmation are required.' }
    $LiveValidationEvidence = Accepted $LiveValidationEvidence 'CodingAssistant-V8-CorrectiveLiveAdapter' 'd11-live-validation.json' $ExpectedCommit 'V8_D11_LIVE_ADAPTER_PASS'
    $live = Read-Json $LiveValidationEvidence
    $preview = Read-Json $live.privateReview
    if ($Confirmation -cne $preview.confirmation -or $preview.bindingSha256 -cne $live.bindingSha256 -or
        $Confirmation -cne ('AUTHORIZE V8 D11 LIVE SOURCE ONLY '+$live.bindingSha256) -or
        $live.previewSha256 -cne (Hash $live.privateReview)) { throw 'Exact preview confirmation mismatch.' }
    $inputs += $LiveValidationEvidence
}
$inputHashes = @{}
foreach ($inputPath in $inputs) { $inputHashes[$inputPath] = Hash $inputPath }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveLiveAdapter') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd11-live-report.json'
$mode = if ($Phase -ceq 'Prepare') { 'ModelFree' } else { 'ExplicitLiveSourceOnly' }
$state = [ordered]@{commit=$ExpectedCommit; acceptedPreparationCommit=$baseline; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); phase=$Phase; mode=$mode; actualInferenceRequested=$false; cohortCommissioned=$false; generatedSourceExecuted=$false; schemaChange=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd11-live-validation.json') -Encoding UTF8 }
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
        RunStage 'live-authority-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_live_authority_refuses_wrong_confirmation_stale_binding_and_replay','--output','Detailed','--no-progress','--no-ansi')
        if (!(Select-String -LiteralPath (Join-Path $out 'live-authority-controls.stdout.txt') -Pattern '^\s*passed .*\.D11_live_authority_refuses_wrong_confirmation_stale_binding_and_replay(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit live authority control pass' }
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
        RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    }
    $values = @{
        CA_V8_D11_LIVE_ADAPTER = '1'
        CA_V8_D11_LIVE_PHASE = $Phase
        CA_V8_D11_PREPARATION_EVIDENCE = $D11PreparationEvidence
        CA_V8_D11_FROZEN_EVIDENCE = $D11FrozenEvidence
        CA_V8_D11_COMMISSION_PREPARATION_EVIDENCE = $D11CommissionPreparationEvidence
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
        CA_V8_D11_LIVE_REPORT = $report
    }
    if ($Phase -ceq 'Commission') {
        $values['CA_V8_D11_LIVE_VALIDATION'] = $LiveValidationEvidence
        $values['CA_V8_D11_LIVE_CONFIRMATION'] = $Confirmation
    }
    $stage = if ($Phase -ceq 'Prepare') { 'owner-read-only-live-preview' } else { 'exact-live-source-only-commission' }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage $stage @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_live_preview_or_exact_source_only_commission','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out ($stage+'.stdout.txt')) -Pattern '^\s*passed .*\.D11_live_preview_or_exact_source_only_commission(?:\s*\(|\()' -Quiet)) {
        throw 'Missing explicit live adapter test pass'
    }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.phase -cne $Phase -or $data.passed -ne $true -or
        $data.bindingSha256 -cnotmatch '^[a-f0-9]{64}$') { throw 'Missing or invalid live adapter report' }
    foreach ($flag in @('generatedSourceExecuted','executionEnabled','coverageApproved','runtimeQualified','productAccepted')) {
        if ($data.$flag -ne $false) { throw "Unsafe or incomplete flag: $flag" }
    }
    if ($Phase -ceq 'Prepare') {
        if ($data.stage -cne 'AwaitingExactD11LiveSourceOnlyAuthorization' -or $data.realDriverInspected -ne $true -or
            $data.historicalEvidenceReadbackPassed -ne $true -or $data.confirmation -cne ('AUTHORIZE V8 D11 LIVE SOURCE ONLY '+$data.bindingSha256)) {
            throw 'Incomplete real-driver preview'
        }
        foreach ($flag in @('cohortCommissioned','actualInferenceRequested','generationAdmissionEnabled','correctiveAdmissionEnabled')) {
            if ($data.$flag -ne $false) { throw "Unexpected live permission in preparation: $flag" }
        }
        $state.marker = 'V8_D11_LIVE_ADAPTER_PASS'
        $state['realDriverInspected'] = $true
        $state['previewSha256'] = Hash $report
    } else {
        if ($data.stage -cne 'AwaitingSeparateExactMappingApprovals' -or $data.cohortCommissioned -ne $true -or
            $data.actualInferenceRequested -ne $true -or @($data.candidates).Count -ne 2) { throw 'Incomplete source-only commissioning result' }
        $state.cohortCommissioned = $true
        $state.actualInferenceRequested = $true
        $state.marker = 'V8_D11_LIVE_SOURCE_ONLY_PASS'
    }
    foreach ($inputPath in $inputs) {
        if ((Hash $inputPath) -cne $inputHashes[$inputPath]) { throw 'Historical validation input changed' }
    }
    Guard
    $state['bindingSha256'] = $data.bindingSha256
    $state['privateReview'] = $report
    $state.status = 'Passed'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private report: $report"
    Write-Host "Binding SHA256: $($data.bindingSha256)"
    if ($Phase -ceq 'Prepare') {
        Write-Host 'No actual inference or source execution. Separate explicit owner authorization required.'
    } else {
        $data.candidates | Select-Object scenario,projectId,rootRunId,finalRunId,expectedOutcome,approvalSha256,reviewFile | Format-List
        Write-Host 'Source-only commissioning complete. Mapping and runtime authorizations remain separate.'
    }
} catch {
    $state.status = 'Failed'
    $state.marker = if ($Phase -ceq 'Prepare') { 'V8_D11_LIVE_ADAPTER_FAIL' } else { 'V8_D11_LIVE_SOURCE_ONLY_FAIL' }
    $state.error = $_.Exception.Message
    if (Test-Path -LiteralPath $report) {
        $failure = Read-Json $report
        $state.cohortCommissioned = $failure.cohortCommissioned
        $state.actualInferenceRequested = $failure.actualInferenceRequested
        $failure | Select-Object commit,phase,stage,passed,cohortCommissioned,actualInferenceRequested | Format-List
    } elseif ($Phase -ceq 'Commission') {
        # Unknown after interruption. Never imply an unused claim without durable readback.
        $state.cohortCommissioned = $null
        $state.actualInferenceRequested = $null
    }
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
