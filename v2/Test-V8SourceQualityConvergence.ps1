# D10 model-free regression and read-only retained D9 diagnostic. No actual-model admission.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit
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
$baseline = 'a396bb265e0c23f5c183967eec1c97d1d121950d'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/Test-V8SourceQualityConvergence.ps1',
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/docs/V8_SOURCE_QUALITY_CONVERGENCE_ADR.md',
    'v2/src/CodingAssistant.Domain/Engineering/EngineeringSourceQuality.cs',
    'v2/src/CodingAssistant.Domain/Engineering/TaskSourceContract.cs',
    'v2/src/CodingAssistant.Domain/Engineering/EngineeringRunState.cs',
    'v2/src/CodingAssistant.Domain/Engineering/EngineeringRunState.Repair.cs',
    'v2/src/CodingAssistant.Domain/Engineering/EngineeringRunState.StagedRepair.cs',
    'v2/src/CodingAssistant.Agents/Engineering/SoftwareEngineerAgent.cs',
    'v2/src/CodingAssistant.Agents/Engineering/SoftwareRepairAgent.cs',
    'v2/tests/CodingAssistant.Domain.Tests/EngineeringTests.cs',
    'v2/tests/CodingAssistant.Agents.Tests/SoftwareEngineerTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/LineageAutonomousConvergenceTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D10RetainedDiagnosticTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
$unexpected = @($changed | Where-Object { $_ -cnotin $allowed })
$missing = @($allowed | Where-Object { $_ -cnotin $changed })
if ($unexpected.Count -or $missing.Count) { throw "D10 scope mismatch: unexpected [$($unexpected -join ', ')]; missing [$($missing -join ', ')]" }
$d4 = 'cdd5ed441b3acced1a1b4f0524741b6c83975744'
Git @('merge-base','--is-ancestor',$d4,$ExpectedCommit) | Out-Host
if (Git @('diff','--name-only',$d4,$ExpectedCommit,'--','tools','src/CodingAssistant.Web/tests/browser/fixtures/calculation-journal','v2/src/CodingAssistant.Web/tests/browser/fixtures/calculation-journal')) {
    throw 'Frozen diagnostic/evaluator or qualification tooling changed'
}
if (Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' }) {
    throw 'Clear existing qualification and Node overrides'
}
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function ReadJson([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
$ledger = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ContractAwareCohort\609b9d58f98d32c5dd7563739d339723e5e74d0eb68b290efeee07132ffb85c0-d9-successor'
$names = @('commission.claim','positive.admission','positive.diagnostic.json','positive.dispatch','positive.host-admission','positive.job-result','positive.run','positive.source.json','validated-preview.json')
function Snapshot {
    $items = @(Get-ChildItem -LiteralPath $ledger -Force)
    if ($items.Count -ne $names.Count -or @($items | Where-Object { $_.Name -cnotin $names -or $_.PSIsContainer -or ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) }).Count) {
        throw 'Retained D9 ledger differs from reported consumed failure'
    }
    $hashes = [ordered]@{}
    foreach ($name in $names) { $hashes[$name] = Hash (Join-Path $ledger $name) }
    $hashes
}
$before = Snapshot
$claim = ReadJson (Join-Path $ledger 'commission.claim')
if ($claim.confirmation -cne 'AUTHORIZE V8 D9 ENVIRONMENTAL SUCCESSOR bd0d527a1eda66a79709eaeb888e4effc65b2f454dedb23f812a963ad5f6cd41' -or
    $claim.binding.commit -cne $baseline -or $claim.binding.maximumSuccessorAttempts -ne 1 -or
    $claim.binding.prior.preparation.maximumRepairAdmissions -ne 0) { throw 'Exact historical D9 claim required' }
$job = ReadJson (Join-Path $ledger 'positive.job-result')
$source = Join-Path $ledger 'positive.source.json'
$package = ReadJson $source
$run = ReadJson (Join-Path $ledger 'positive.run')
$diagnostic = ReadJson (Join-Path $ledger 'positive.diagnostic.json')
if ($job.state -cne 'Succeeded' -or $diagnostic.disposition -cne 'SOURCE_CONTRACT_VIOLATIONS' -or
    $package.scope.engineeringRunId -cne $run.runId -or $package.scope.sourceFingerprint -cne $diagnostic.sourceSha256 -or
    $diagnostic.packageSha256 -cne $before['positive.source.json']) { throw 'Retained positive source/job/diagnostic mismatch' }
foreach ($flag in @('generatedSourceExecuted','executionEnabled','runtimeQualified','productAccepted','coverageApproved')) {
    if ($diagnostic.$flag -ne $false) { throw "Unsafe or missing diagnostic flag: $flag" }
}
$diagnosticScript = Join-Path $root 'tools\m4\v2_source_contract_diagnostic.mjs'
if ((Hash $diagnosticScript) -cne $claim.binding.prior.preparation.diagnosticSha256) { throw 'Frozen diagnostic pin mismatch' }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-SourceQualityConvergence') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); mode='ModelFree'; retainedD9Ledger=$ledger; retainedD9Hashes=$before; retainedD9ReadbackPassed=$false; actualInferenceRequested=$false; cohortCommissioned=$false; generatedSourceExecuted=$false; executionEnabled=$false; coverageApproved=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd10-validation-evidence.json') -Encoding UTF8 }
function RunStage([string]$Name,[string[]]$Arguments,[string]$Executable = 'dotnet.exe',[string]$WorkingDirectory = $v2,[int]$ExpectedExit = 0) {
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
        if ($null -eq $row.exitCode -or $row.exitCode -ne $ExpectedExit) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        $row.seconds = [Math]::Round($timer.Elapsed.TotalSeconds,2)
        SaveState
        foreach ($file in @($stdout,$stderr)) {
            if (Test-Path -LiteralPath $file) {
                Get-Content -LiteralPath $file -Tail 25 | Write-Host
                if ($row.exitCode -ne $ExpectedExit) {
                    Select-String -LiteralPath $file -Pattern '^\s*failed ', 'Assert\.', 'error [A-Z]+[0-9]+:', 'error WHITESPACE:', 'Exception:' -Context 0,6 |
                        Select-Object -First 20 | ForEach-Object { Write-Host $_.ToString() }
                }
            }
        }
        Write-Host "$Name elapsed $($row.seconds)s | exit $($row.exitCode)"
    }
}
function RequirePassed([string]$Stage,[string]$Test) {
    if (!(Select-String -LiteralPath (Join-Path $out ($Stage+'.stdout.txt')) -Pattern ('^\s*passed .*\.'+[regex]::Escape($Test)+'(?:\s*\(|\()') -Quiet)) {
        throw "Missing explicit passing test: $Test"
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
    # Use the same pinned Node runner and canonical JSON equality as the original D9 host.
    # Never compare PowerShell's reserialized JSON strings or ignore any diagnostic field.
    $readbackEnvironment = @{
        CA_V8_D10_RETAINED_READBACK = '1'
        CA_V8_REPO = $root
        CA_V8_D10_REPRODUCED = (Join-Path $out 'retained-diagnostic-reproduced.json')
    }
    try {
        foreach ($key in $readbackEnvironment.Keys) { [Environment]::SetEnvironmentVariable($key,$readbackEnvironment[$key],'Process') }
        RunStage 'retained-diagnostic' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D10_retained_diagnostic','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $readbackEnvironment.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    RequirePassed 'retained-diagnostic' 'D10_retained_diagnostic_comparison_preserves_all_values_and_array_order'
    RequirePassed 'retained-diagnostic' 'D10_retained_diagnostic_reproduces_with_original_pins_and_canonical_json'
    $reproducedPath = $readbackEnvironment.CA_V8_D10_REPRODUCED
    if (!(Test-Path -LiteralPath $reproducedPath -PathType Leaf)) { throw 'Missing reproduced diagnostic artifact' }
    $state['reproducedDiagnosticSha256'] = Hash $reproducedPath
    $state.retainedD9ReadbackPassed = $true
    SaveState
    RunStage 'source-quality-domain' @('test','--project','tests/CodingAssistant.Domain.Tests','--no-build','--filter','Source_quality','--output','Detailed','--no-progress','--no-ansi')
    foreach ($test in @('Source_quality_rejects_cross_task_dynamic_evaluation_before_any_write','Source_quality_literal_button_contract_is_conservative','Source_quality_repair_checks_all_completed_tasks_and_entire_projection','Source_quality_rejects_replacement_from_truncated_prior_context')) {
        RequirePassed 'source-quality-domain' $test
    }
    RunStage 'source-quality-agent' @('test','--project','tests/CodingAssistant.Agents.Tests','--no-build','--filter','Source_quality','--output','Detailed','--no-progress','--no-ansi')
    RequirePassed 'source-quality-agent' 'Source_quality_delivers_approved_contract_and_corrects_dynamic_evaluation'
    RunStage 'lineage' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Bounded_lineage_automatically_coordinates_and_admits_an_exact_second_repair_or_stops','--output','Detailed','--no-progress','--no-ansi')
    RequirePassed 'lineage' 'Bounded_lineage_automatically_coordinates_and_admits_an_exact_second_repair_or_stops'
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $after = Snapshot
    foreach ($name in $names) { if ($after[$name] -cne $before[$name]) { throw "Historical file changed: $name" } }
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_SOURCE_QUALITY_CONVERGENCE_PASS'
    SaveState
    Write-Host $state.marker
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_SOURCE_QUALITY_CONVERGENCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence: $(Join-Path $out 'd10-validation-evidence.json')"
}
