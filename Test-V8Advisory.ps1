# Focused model-free QA advisory and owner discrepancy qualification; no actual inference or execution.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-Advisory')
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
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'advisory-evidence.json') -Encoding UTF8 }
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
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Evidence directory: $out"
SaveState
try {
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    if (Test-Path Env:CA_BEHAVIORAL_DRIVER_PINS_JSON) { throw 'Unset host driver configuration for model-free qualification' }
    $tests = @(
        'Advisory_preserves_original_verdicts_and_requires_each_exact_owner_decision',
        'Advisory_failure_and_false_favorable_QA_cannot_override_missing_static_evidence',
        'Late_advisory_reply_after_mapping_revocation_never_commits_authority',
        'Delayed_discrepancy_decision_cannot_override_mapping_revocation',
        'All_addressed_advisory_still_refuses_legacy_native_authority_and_stale_mapping',
        'Owner_mapping_approval_is_exact_durable_revocable_and_never_coverage_authority',
        'Delayed_mapping_approval_cannot_override_concurrent_revocation'
    )
    foreach ($test in $tests) {
        RunStage $test @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',$test,'--output','Detailed','--no-progress','--no-ansi')
        if (!(Select-String -LiteralPath (Join-Path $out ($test+'.stdout.txt')) -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'\s+\(') -Quiet)) {
            throw "Missing explicit test pass: $test"
        }
    }
    RunStage 'legacy-review' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Behavioral_review_requires_real_role_receipts_for_exact_evaluator_and_never_authorizes_execution','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'catalog' @('test','--project','tests/CodingAssistant.Domain.Tests','--no-build','--filter','Catalog_carries_the_v1_kinds_and_the_job_kinds','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src/CodingAssistant.Infrastructure','--startup-project','src/CodingAssistant.Infrastructure','--no-build')
    $state['coverageAuthorized'] = $false
    $state['runtimeQualified'] = $false
    $state['productAccepted'] = $false
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_ADVISORY_PASS'
    SaveState
    Get-Content -LiteralPath (Join-Path $out 'advisory-evidence.json') -Raw | Write-Host
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host 'V8_ADVISORY_FAIL' -ForegroundColor Red
    throw
} finally {
    Write-Host "Evidence directory: $out"
}
