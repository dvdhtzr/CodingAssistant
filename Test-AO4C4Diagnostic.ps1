# AO4-C4 diagnostic only. No model inference, production execution or milestone acceptance.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO4C4Diagnostic')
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
    Write-Host 'AO4_C4_DIAGNOSTIC_FAIL' -ForegroundColor Red
    throw
}
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$false; executionEnabled=$false; profileReport=$null; pairedReport=$null}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ao4-c4-diagnostic-evidence.json') -Encoding UTF8 }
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
    $profileReport = Join-Path $out 'profile.json'
    foreach ($name in @('CA_AO4_PAIRED_QUALIFY','CA_AO4_PROFILE','CA_AO4_PAIRED_REPORT')) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
    }
    $env:CA_AO4_PAIRED_QUALIFY = '1'
    $env:CA_AO4_PROFILE = '1'
    $env:CA_AO4_PAIRED_REPORT = $profileReport
    try {
        RunStage 'diagnostic-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } catch {
        if ($state.stages[-1].exitCode -ne 2 -or !(Test-Path -LiteralPath $profileReport)) { throw }
        $failed = Get-Content -LiteralPath $profileReport -Raw | ConvertFrom-Json
        if ($failed.passed -ne $false -or $failed.addedMs -le $failed.allowedMs) { throw }
    } finally {
        foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $profileReport)) { throw 'Missing diagnostic report' }
    $profile = Get-Content -LiteralPath $profileReport -Raw | ConvertFrom-Json
    $state.profileReport = $profileReport
    $state.profileReportSha256 = (Get-FileHash -LiteralPath $profileReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    if ($profile.profileSchemaVersion -ne 2 -or $profile.diagnosticProfiling -ne $true -or
        $profile.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $profile.pairs -ne 10 -or $profile.completionMode -cne 'ExactDurableJobWait' -or
        $profile.balancedPairOrder -ne $true -or $profile.warmupExcluded -ne $true -or
        $profile.hostStartupExcluded -ne $true -or $profile.actualInference -ne $false -or
        $profile.browserConnected -ne $false -or $profile.equivalentSourceFingerprints -ne $true -or
        $profile.equivalentRoleLeaseStates -ne $true -or @($profile.roles).Count -ne 6 -or
        @($profile.offSamplesMs).Count -ne 10 -or @($profile.onSamplesMs).Count -ne 10 -or
        @($profile.observationCounts).Count -ne 10 -or @($profile.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($profile.artifactCounts).Count -ne 10 -or @($profile.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($profile.profiles).Count -ne 20) { throw 'Diagnostic report incomplete' }
    foreach ($sample in $profile.profiles) {
        $ops = @{}
        foreach ($op in $sample.operations) { $ops[$op.kind] = $op }
        foreach ($kind in @('invocation.pipeline','invocation.core','ef.event.CommandExecuted','ef.context-lifetime','ef.event.SaveChangesCompleted')) {
            if (!$ops.ContainsKey($kind) -or $ops[$kind].calls -lt 1) { throw "Missing diagnostic scope: $kind" }
        }
        if ($ops.ContainsKey('ef.diagnostic-error')) { throw 'EF diagnostic collection failed' }
        if (!$(@($sample.operations | Where-Object { $_.kind -like 'ef.command.activity-write.*' }).Count)) { throw 'Missing direct activity SQL classification' }
        if ($sample.enabled) {
            foreach ($kind in @('artifact.receipt.persist','artifact.receipt.match','artifact.receipt.lease-query','artifact.receipt.save','artifact.receipt.savepoint-create','artifact.receipt.savepoint-release','artifact.receipt.hash','artifact.receipt.serialize','artifact.candidate.accept')) {
                if (!$ops.ContainsKey($kind) -or $ops[$kind].calls -lt 6) { throw "Incomplete receipt phase: $kind" }
            }
            if ($ops['artifact.receipt.save'].calls -ne 6) { throw 'Unexpected receipt save count' }
        } elseif ($ops.ContainsKey('artifact.receipt.save')) {
            throw 'Disabled workload performed receipt save'
        }
    }
    Guard
    $state.status = 'DiagnosticCompleteNotAcceptance'
    $state.marker = 'AO4_C4_DIAGNOSTIC_COMPLETE'
    SaveState
    Write-Host "Diagnostic overhead: $($profile.addedMs) ms | budget: $($profile.allowedMs) ms"
    Write-Host "Evidence directory: $out"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_C4_DIAGNOSTIC_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host "Evidence directory: $out"
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
}
