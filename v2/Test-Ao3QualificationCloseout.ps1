# Owner-local AO3 Batch 1. No model switching, production activation or generated execution.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$PhaseAEvidence,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO3-Closeout')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$baseline = '9434296383254773f9ca9bed74599564917be588'
$combined = 'a815383140cd5eacb6d15df762b60367dd076911'
$branch = 'feature/agent-observatory-ao3'
$model = 'qwen3.6:35b-a3b'
$digest = 'a7eb95c53bcf96b4bdd008d0fab4a5dac88047d9c1a7a9ab88ed453423fbd87c'
$env:MSBUILDDISABLENODEREUSE = '1'
function Invoke-CheckedGit([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Invoke-CheckedGit @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Invoke-CheckedGit @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Invoke-CheckedGit @('status','--porcelain')) { throw 'Dirty worktree' }
    $version = Invoke-RestMethod 'http://127.0.0.1:11434/api/version' -TimeoutSec 5
    if ($version.version -ne '0.40.18') { throw 'Ollama version mismatch' }
    $tags = Invoke-RestMethod 'http://127.0.0.1:11434/api/tags' -TimeoutSec 5
    $match = @($tags.models | Where-Object { $_.name -ceq $model -and $_.digest -ceq $digest })
    if ($match.Count -ne 1) { throw 'Required exact local model missing or changed' }
}
function AssertEvidence($e, $commit, $tag, $mode, [bool]$pass) {
    if ($e.commit -cne $commit -or $e.model -cne $tag -or $e.mode -cne $mode -or
        $e.passed -isnot [bool] -or $e.passed -ne $pass -or
        $e.productionActivation -isnot [bool] -or $e.productionActivation -or
        $e.executionEnabled -isnot [bool] -or $e.executionEnabled -or
        $e.serverVersion -ne '0.40.18' -or $e.contractRevision -ne 1 -or
        $e.temperature -ne 0.2 -or $e.numCtx -ne 16384 -or $e.numPredict -ne 8000 -or
        $e.thinking -isnot [bool] -or $e.thinking -or $e.scriptedEngineerCalls -ne 0) { throw "Invalid evidence: $tag / $mode" }
    if ($pass -and ($e.stage -ne 'Complete' -or $e.sourceState -ne 'Generated' -or
        $e.sourceWrites -ne 2 -or $e.sourceProofs -ne 2 -or $e.consultations -lt 1 -or
        $e.safeAnswerReadback -ne $true -or $e.atlasResultReadback -ne $true -or @($e.terminalCodes).Count -ne 0)) { throw 'Incomplete PASS evidence' }
    if ($pass -and $mode -eq 'Native' -and ($e.digest -cne $digest -or $e.nativeCompleted -lt 1 -or
        $e.nativeCallReadback -ne $true -or $e.nativeContinuationReadback -ne $true)) { throw 'Incomplete Native evidence' }
    if ($pass -and $mode -eq 'Streaming' -and ($e.midstreamReadback -ne $true -or $e.readerGap -ne $true)) { throw 'Incomplete Streaming evidence' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Invoke-CheckedGit @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Write-Host "Repository: $root | Branch: $branch | HEAD: $ExpectedCommit | Directory: $PSScriptRoot"
# Only explicitly reviewed documentation/harness changes are permitted since measured baseline.
foreach ($base in @($baseline,$combined)) {
    & git.exe -C $root merge-base --is-ancestor $base $ExpectedCommit
    if ($LASTEXITCODE -ne 0) { throw 'Historical revision is not ancestor' }
    $changed = @(Invoke-CheckedGit @('diff','--name-only',$base,$ExpectedCommit))
    if (@($changed | Where-Object { $_ -notin @('v2/docs/AGENT_OBSERVATORY_PLAN.md','v2/Test-Ao3QualificationCloseout.ps1','v2/Test-Ao3ActualModel.ps1') }).Count) { throw 'Implementation differs from historical qualification revision' }
}
$inputPath = (Resolve-Path -LiteralPath $PhaseAEvidence).Path
$historical = Get-Content -LiteralPath $inputPath -Raw | ConvertFrom-Json
if ($historical.commit -cne $baseline -or $historical.branch -cne $branch -or $historical.stopReason -or @($historical.pairs).Count -ne 10) { throw 'Incomplete or wrong Phase A matrix' }
$models = @('qwen3-coder:30b','qwen3.6:35b-a3b','qwen3.8:27b','gemma4:26b','qwen3:30b')
foreach ($tag in $models) {
    foreach ($mode in @('Streaming','Native')) {
        $rows = @($historical.pairs | Where-Object { $_.model -ceq $tag -and $_.mode -ceq $mode })
        if ($rows.Count -ne 1) { throw 'Duplicate/missing historical row' }
        $row = $rows[0]
        $pass = ($mode -eq 'Streaming' -and $tag -in @('gemma4:26b','qwen3.8:27b')) -or ($mode -eq 'Native' -and $tag -eq $model)
        AssertEvidence $row.evidence $baseline $tag $mode $pass
        if ($pass -and $row.marker -cne ('AO3_ACTUAL_'+$mode.ToUpperInvariant()+'_PASS')) { throw 'Historical marker mismatch' }
        if ($pass -and $mode -eq 'Streaming' -and ($row.status -ne 'Passed' -or $null -eq $row.exitCode -or $row.exitCode -ne 0)) { throw 'Streaming launcher not verified' }
        if ($pass -and $mode -eq 'Native' -and ($row.status -ne 'PassedEvidenceExitUnknown' -or $null -ne $row.exitCode -or $row.reconciliation.reportSha256 -ine '9E1E00E5F9BDB6D41274C11B4BE0954396189AB5327F15718753CF1DABF093C7')) { throw 'Historical Native reconciliation mismatch' }
        if (-not $pass -and ($row.status -ne 'Failed' -or $row.marker)) { throw 'Historical failure status mismatch' }
    }
}
# One attempt per exact revision; persistent directory prevents implicit retries even after interruption.
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Diagnostics must be outside repository' }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$out = Join-Path $OutputDirectory $ExpectedCommit
New-Item -ItemType Directory -Path $out -ErrorAction Stop | Out-Null
$state = [ordered]@{commit=$ExpectedCommit; historicalCommit=$baseline; combinedCommit=$combined; historicalSha256=(Get-FileHash -LiteralPath $inputPath).Hash; status='Running'; exitCode=$null; marker=$null; reportSha256=$null; error=$null}
function SaveState { $state | ConvertTo-Json -Depth 50 | Set-Content -LiteralPath (Join-Path $out 'closeout.json') -Encoding UTF8 }
SaveState
Copy-Item -LiteralPath $inputPath -Destination (Join-Path $out 'phase-a-original.json')
$stdout = Join-Path $out 'launcher.stdout.txt'
$stderr = Join-Path $out 'launcher.stderr.txt'
$p = $null
try {
    Guard
    $p = Start-Process -FilePath (Join-Path $PSHOME 'powershell.exe') -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-File','.\Test-Ao3ActualModel.ps1','-ExpectedCommit',$ExpectedCommit,'-Model',$model,'-Mode','Native') -WorkingDirectory $PSScriptRoot -NoNewWindow -RedirectStandardOutput $stdout -RedirectStandardError $stderr -PassThru
    $handle = $p.Handle
    $state.launcherPid = $p.Id
    SaveState
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $formatDone = $false
    while (-not $p.WaitForExit(2000)) {
        Guard
        if (Select-String -LiteralPath $stdout -Pattern '^>> dotnet build ' -Quiet) { $formatDone = $true }
        if (-not $formatDone -and $clock.Elapsed.TotalSeconds -ge 300) { throw 'Format/startup timeout' }
        if ($clock.Elapsed.TotalSeconds -ge 900) { throw 'Launcher timeout' }
        Write-Host ("Native confirmation elapsed {0:N0}s" -f $clock.Elapsed.TotalSeconds)
    }
    $p.WaitForExit()
    $state.exitCode = $p.ExitCode
    SaveState
    $output = (Get-Content -LiteralPath $stdout -Raw) + "`n" + (Get-Content -LiteralPath $stderr -Raw)
    $paths = @([regex]::Matches($output,'(?im)^Metadata-only qualification report:\s*([^\r\n]+)') | ForEach-Object { $_.Groups[1].Value.Trim() } | Select-Object -Unique)
    if ($paths.Count -ne 1) { throw 'Missing or ambiguous qualification report' }
    $report = $paths[0]
    if ([IO.Path]::GetFullPath((Split-Path -Parent $report)) -ine [IO.Path]::GetFullPath($env:TEMP) -or (Split-Path -Leaf $report) -notmatch '^ca-ao3-actual-model-[a-f0-9]{32}\.log\.actual\.json$') { throw 'Unexpected report path' }
    $prefix = (Split-Path -Leaf $report) -replace '\.actual\.json$',''
    Get-ChildItem -LiteralPath $env:TEMP -File -Filter ($prefix+'*') | Copy-Item -Destination $out
    $state.reportSha256 = (Get-FileHash -LiteralPath $report).Hash
    $e = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    $state.evidence = $e
    $markers = @([regex]::Matches($output,'(?m)^AO3_ACTUAL_(?:NATIVE|COMBINED|STREAMING)_PASS\s*$') | ForEach-Object { $_.Value.Trim() })
    $state.marker = $markers -join ','
    SaveState
    AssertEvidence $e $ExpectedCommit $model 'Native' $true
    if ($null -eq $state.exitCode -or $state.exitCode -ne 0 -or $markers.Count -ne 1 -or $markers[0] -cne 'AO3_ACTUAL_NATIVE_PASS') { throw 'Native launcher success not established' }
    Guard
    $state.status = 'Passed'
    SaveState
    Write-Host 'AO3_QUALIFICATION_CLOSEOUT_PASS'
} catch {
    $state.status = 'Stopped'
    $state.error = $_.Exception.Message
    SaveState
    if ($null -ne $p -and -not $p.HasExited) {
        # Only terminate the exact owned launcher tree, not unrelated dotnet processes.
        & taskkill.exe /PID $p.Id /T /F | Out-Host
        $null = $p.WaitForExit(10000)
    }
    throw
} finally {
    if ($null -ne $p) { $p.Dispose() }
    Write-Host "Closeout evidence: $out"
}
