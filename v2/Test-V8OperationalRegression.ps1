# Model-free Windows qualification for integrated V8 route, delivery, recovery and browser acceptance.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-OperationalRegression')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-operational-acceptance'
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
# Do not inherit explicit owner-host qualification opt-ins from another terminal workflow.
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' })
if ($optIns.Count -gt 0) { throw "Unset explicit CA_ opt-in flags before model-free validation: $($optIns.Name -join ', ')" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Evidence must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$false; executionEnabled=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'operational-regression-evidence.json') -Encoding UTF8 }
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
    RunStage 'recovery-runner-focused' @('test','--project','tests/CodingAssistant.Application.Tests','--no-build','--filter','Recovery_fences_late_worker_outcomes_and_explicit_resume_until_attempt_drains','--output','Detailed','--no-progress','--no-ansi')
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        RunStage ("recovery-host-focused-" + $attempt) @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Restart_interrupts_an_inflight_repair_and_a_late_reply_neither_replays_inference_nor_saves_source','--output','Detailed','--no-progress','--no-ansi')
    }
    RunStage 'repair-authority-focused' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Owner_authorized_repair_generates_exact_scoped_source_from_parent_and_keeps_parent_immutable','--output','Detailed','--no-progress','--no-ansi')
    foreach ($filter in @(
        'Atlas_review_overlay_and_repair_progress_are_exact_run_owner_readbacks_not_authority',
        'Completed_ordinary_repair_can_start_exact_new_coordination_but_never_replays_inference',
        'Lineage_routes_progress_across_two_distinct_inherited_assignments_without_widening_authority',
        'Delivery_does_not_erase_open_same_source_concerns_after_a_clean_replacement_review'
    )) {
        RunStage $filter @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',$filter,'--output','Detailed','--no-progress','--no-ansi')
    }
    RunStage 'issue-verification-focused' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Standalone_issue_verification_pins_original_occurrence_and_current_candidate_without_closing_issue','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'behavioral-transport-focused' @('test','--project','tests/CodingAssistant.Agents.Tests','--no-build','--filter','Behavioral_review_uses_exact_verdict_schema_without_changing_generic_QA','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'behavioral-verdict-diagnostics' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Behavioral_verdict_diagnostics_do_not_accept_invalid_answers','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'semantic-evidence-focused' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Semantic_review_preserves_exact_evaluator_and_indexes_each_mapped_case','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'behavioral-review-focused' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Behavioral_review_requires_real_role_receipts_for_exact_evaluator_and_never_authorizes_execution','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'fixed-roster-focused' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Production_roster_ignores_project_selection_and_fails_closed_for_missing_models','--output','Detailed','--no-progress','--no-ansi')
    foreach ($filter in @(
        'Versioned_coverage_seal_is_recaptured_at_every_native_transition',
        'Legacy_favorable_review_cannot_be_sealed_or_supply_versioned_authority',
        'Advisory_preserves_original_verdicts_and_requires_each_exact_owner_decision'
    )) {
        RunStage $filter @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',$filter,'--output','Detailed','--no-progress','--no-ansi')
        if (!(Select-String -LiteralPath (Join-Path $out ($filter+'.stdout.txt')) -Pattern ('^\s*passed .*\.'+[regex]::Escape($filter)+'(?:\s*\(|\()') -Quiet)) {
            throw "Missing explicit coverage test pass: $filter"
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
    $state.marker = 'V8_OPERATIONAL_REGRESSION_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_OPERATIONAL_REGRESSION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
