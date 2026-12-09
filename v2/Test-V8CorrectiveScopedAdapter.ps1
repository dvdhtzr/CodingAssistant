# D11 scoped adapter model-free validation; no commissioning switch.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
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
# Exact D11 scoped adapter delta after accepted preparation.
$baseline = 'efb8445b331f9c93b58f21aeaa52b98dc466bf6d'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/Test-V8CorrectiveScopedAdapter.ps1',
    'v2/src/CodingAssistant.Application/Engineering/BoundedSourceDiagnostic.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/EfEngineeringStore.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/EfRepairCycleStore.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/EfRepairCycleStore.Admission.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/EfEngineeringVerificationReader.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/LineageRepairEvidence.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/EfBoundedSourceDiagnosticEvidence.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/EfCorrectiveQualificationEvidence.cs',
    'v2/src/CodingAssistant.Infrastructure/Persistence/ICorrectiveQualificationAdmissionGate.cs',
    'v2/tests/CodingAssistant.Host.Tests/D11CorrectivePreparationTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D11ScopedAdapterTests.cs'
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
            $candidate.commit -ceq $baseline -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq 'V8_D11_PREPARATION_FOUNDATION_PASS'
        })
    if ($matches.Count -ne 1) { throw 'Expected one exact accepted D11 preparation report; specify -D11PreparationEvidence if ambiguous' }
    $D11PreparationEvidence = $matches[0].FullName
}
$D11PreparationEvidence = (Get-Item -LiteralPath $D11PreparationEvidence).FullName
$preparation = Read-Json $D11PreparationEvidence
if ($preparation.commit -cne $baseline -or $preparation.status -cne 'Passed' -or $preparation.marker -cne 'V8_D11_PREPARATION_FOUNDATION_PASS') { throw 'Exact accepted D11 foundation required' }
$preparationHash = Hash $D11PreparationEvidence
$preparationReview = (Get-Item -LiteralPath $preparation.privateReview).FullName
$preparationReviewHash = Hash $preparationReview
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveScopedValidation') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd11-scoped-preparation.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); mode='ModelFree'; actualInferenceRequested=$false; cohortCommissioned=$false; generatedSourceExecuted=$false; schemaChange=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd11-scoped-validation.json') -Encoding UTF8 }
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
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing D11 scoped private report' }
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
    $state['bindingSha256'] = $data.bindingSha256
    $state['privateReview'] = $report
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_D11_SCOPED_ADAPTER_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private review: $report"
    Write-Host "Review binding SHA256: $($data.bindingSha256)"
    Write-Host 'No actual-model commissioning or runtime execution authorized.'
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_D11_SCOPED_ADAPTER_FAIL'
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
