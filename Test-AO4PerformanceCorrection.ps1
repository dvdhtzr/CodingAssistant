# Focused AO4 corrective qualification. No model inference, production execution or milestone acceptance.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO4PerformanceCorrection')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/ao4-six-role-observability'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain','--untracked-files=all')) { throw 'Dirty worktree' }
}
try {
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant'
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) { throw 'Wrong worktree: use the consolidated CodingAssistant checkout' }
$gitRoot = (Git @('rev-parse','--show-toplevel')).Replace('/','\')
if ([IO.Path]::GetFullPath($gitRoot) -ine [IO.Path]::GetFullPath($root)) { throw 'Git repository root mismatch' }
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
} catch {
    Write-Host 'AO4_PERFORMANCE_CORRECTION_FAIL' -ForegroundColor Red
    throw
}
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$false; executionEnabled=$false; profileReport=$null; pairedReport=$null}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ao4-performance-correction-evidence.json') -Encoding UTF8 }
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
$prior = @{}
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    RunStage 'agent-invoker-regression' @('test','--project','tests/CodingAssistant.Agents.Tests','--no-build','--filter-class','CodingAssistant.Agents.Tests.AgentInvokerTests','--output','Detailed','--no-progress','--no-ansi')
    $pairedReport = Join-Path $out 'paired.json'
    $profileReport = Join-Path $out 'profile.json'
    foreach ($name in @('CA_AO4_PAIRED_QUALIFY','CA_AO4_PROFILE','CA_AO4_PAIRED_REPORT')) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
    }
    $env:CA_AO4_PAIRED_QUALIFY = '1'
    $env:CA_AO4_PROFILE = '0'
    $env:CA_AO4_PAIRED_REPORT = $pairedReport
    $arguments = @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    try {
        try {
            RunStage 'paired-six-role-model-free-overhead' $arguments
        } catch {
            if (!(Test-Path -LiteralPath $pairedReport)) { throw }
            $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
            $state.pairedReport = $pairedReport
            Get-Content -LiteralPath $pairedReport -Raw | Write-Host
            if ($paired.passed -eq $false -and $paired.addedMs -gt $paired.allowedMs) {
                Guard
                $env:CA_AO4_PROFILE = '1'
                $env:CA_AO4_PAIRED_REPORT = $profileReport
                try {
                    RunStage 'diagnostic-profile-after-budget-failure' $arguments
                } catch {
                    Write-Host 'Diagnostic exited nonzero; inspect its separate report and logs.'
                }
                if (Test-Path -LiteralPath $profileReport) {
                    $state.profileReport = $profileReport
                    Get-Content -LiteralPath $profileReport -Raw | Write-Host
                }
            }
            throw 'Unprofiled paired qualification failed; no corrective pass.'
        }
        if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Missing paired report' }
        $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
        $state.pairedReport = $pairedReport
        $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
        Get-Content -LiteralPath $pairedReport -Raw | Write-Host
        if ($paired.passed -ne $true -or $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
            $paired.pairs -ne 10 -or $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
            $paired.diagnosticProfiling -ne $false -or
            $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
            $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
            @($paired.observationCounts).Count -ne 10 -or @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
            @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
            @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
            $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired report mismatch' }
    } finally {
        foreach ($name in @('CA_AO4_PAIRED_QUALIFY','CA_AO4_PROFILE','CA_AO4_PAIRED_REPORT')) {
            [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process')
        }
    }
    Guard
    RunStage 'ao4-real-host-matrix-regression' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.Ao4WorkflowMatrixTests','--output','Detailed','--no-progress','--no-ansi')
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote changed during validation' }
    Guard
    $state.status = 'FocusedCorrectionPassed'
    $state.marker = 'AO4_PERFORMANCE_CORRECTION_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_PERFORMANCE_CORRECTION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
