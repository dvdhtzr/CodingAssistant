# D5 model-free Windows validation; no inference, cohort commissioning, repair or generated execution.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-TaskSourceContract')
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
# D5 may add only its explicitly reviewed implementation, test, harness and roadmap files.
$baseline = 'cdd5ed441b3acced1a1b4f0524741b6c83975744'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/docs/V8_TASK_SOURCE_CONTRACT_ADR.md',
    'v2/Test-V8TaskSourceContract.ps1',
    'v2/src/CodingAssistant.Domain/Engineering/TaskSourceContract.cs',
    'v2/src/CodingAssistant.Domain/Engineering/EngineeringRunState.cs',
    'v2/src/CodingAssistant.Domain/Planning/ImplementationOutline.cs',
    'v2/src/CodingAssistant.Agents/Engineering/SoftwareEngineerAgent.cs',
    'v2/src/CodingAssistant.Web/src/observatory/observation.ts',
    'v2/src/CodingAssistant.Web/tests/observation.test.ts',
    'v2/tests/CodingAssistant.Domain.Tests/EngineeringTests.cs',
    'v2/tests/CodingAssistant.Agents.Tests/SoftwareEngineerTests.cs',
    'v2/tests/CodingAssistant.Agents.Tests/NativeEngineerLoopTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/EngineeringEndpointTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
$unexpected = @($changed | Where-Object { $_ -cnotin $allowed })
$missing = @($allowed | Where-Object { $_ -cnotin $changed })
if ($unexpected.Count -gt 0 -or $missing.Count -gt 0) {
    throw "D5 scope mismatch: unexpected [$($unexpected -join ', ')]; missing [$($missing -join ', ')]"
}
# Do not inherit explicit owner-host qualification opt-ins from another terminal workflow.
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' })
if ($optIns.Count -gt 0) { throw "Unset all CA_ overrides before D5 model-free validation: $($optIns.Name -join ', ')" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Evidence must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); mode='ModelFree'; actualInferenceRequested=$false; cohortCommissioned=$false; generatedSourceExecuted=$false; schemaChange=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'task-source-contract-evidence.json') -Encoding UTF8 }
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
    RunStage 'task-contract-domain' @('test','--project','tests/CodingAssistant.Domain.Tests','--no-build','--filter','Task_source_contract','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'task-contract-agents' @('test','--project','tests/CodingAssistant.Agents.Tests','--no-build','--filter','Task_source_contract','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'task-contract-host' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Task_source_contract','--output','Detailed','--no-progress','--no-ansi')
    $required = [ordered]@{
        'task-contract-domain' = @(
            'Task_source_contract_rechecks_current_and_completed_tasks_before_any_source_write',
            'Task_source_contract_uses_projected_full_source_and_preserves_unchanged_files',
            'Task_source_contract_rejects_spoofed_ambiguous_or_inactive_markup',
            'Task_source_contract_invalid_or_unknown_declarations_cannot_be_approved',
            'Task_source_contract_duplicate_declarations_are_refused',
            'Task_source_contract_can_express_the_two_D4_literal_markup_requirements_without_product_specific_code',
            'Task_source_contract_literal_text_is_not_a_browser_accessible_name_claim'
        )
        'task-contract-agents' = @(
            'Task_source_contract_corrects_rejected_markup_within_existing_attempt_budget',
            'Task_source_contract_exhaustion_never_creates_a_fourth_attempt',
            'Task_source_contract_native_candidate_correction_uses_existing_attempt_and_lease_budget',
            'Task_source_contract_native_exhaustion_does_not_accept_or_replay_a_candidate'
        )
        'task-contract-host' = @(
            'Task_source_contract_host_only_persists_corrected_source_and_accepted_provenance',
            'Task_source_contract_host_exhaustion_preserves_completed_source_and_does_not_replay',
            'Task_source_contract_host_independently_refuses_an_agent_that_bypasses_validation'
        )
    }
    foreach ($stage in $required.Keys) {
        foreach ($test in $required[$stage]) {
            if (!(Select-String -LiteralPath (Join-Path $out ($stage+'.stdout.txt')) -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'(?:\s*\(|\()') -Quiet)) {
                throw "Missing explicit passing test: $test"
            }
        }
    }
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs') $node $web
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_TASK_SOURCE_CONTRACT_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_TASK_SOURCE_CONTRACT_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
