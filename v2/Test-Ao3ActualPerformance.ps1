# Owner-local controlled AO3 real-wire replay evidence, not paired live-model acceptance.
# No model downloads, production activation, generated execution, or automatic retries.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO3-ActualPerformance')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/ao3-final-acceptance'
$model = 'qwen3.5:9b'
$digest = '56671c2ab9385f9cfcb404638e32cd62d88e3501d44822208363c010179a3c90'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain')) { throw 'Dirty worktree' }
    $version = Invoke-RestMethod 'http://127.0.0.1:11434/api/version' -TimeoutSec 5
    if ($version.version -cne '0.40.18') { throw 'Ollama version mismatch' }
    $tags = Invoke-RestMethod 'http://127.0.0.1:11434/api/tags' -TimeoutSec 5
    $matches = @($tags.models | Where-Object { $_.name -ceq $model })
    if ($matches.Count -ne 1 -or $matches[0].digest -cne $digest) { throw 'Qualified installed model digest mismatch' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required.' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Diagnostics must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$state = [ordered]@{
    commit=$ExpectedCommit; branch=$branch; model=$model; digest=$digest; serverVersion='0.40.18'
    status='Running'; marker=$null; error=$null; stages=@(); controlledReport=$null; actualPairedLivePerformanceEstablished=$false
    budgetPercent=10; productionActivation=$false; executionEnabled=$false
}
function SaveState { $state | ConvertTo-Json -Depth 40 | Set-Content -LiteralPath (Join-Path $out 'actual-performance.json') -Encoding UTF8 }
function RunStage([string]$Name,[string[]]$Arguments) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; arguments=$Arguments; exitCode=$null; seconds=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Write-Host ">> $Name | dotnet $($Arguments -join ' ')"
    SaveState
    $p = $null
    try {
        $p = Start-Process -FilePath dotnet.exe -ArgumentList $Arguments -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle = $p.Handle
        Write-Host "PID $($p.Id) | $stdout"
        while (!$p.WaitForExit(30000)) { Write-Host "$Name elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s" }
        $row.exitCode = $p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        $row.seconds = [Math]::Round($timer.Elapsed.TotalSeconds,2)
        SaveState
        foreach ($file in @($stdout,$stderr)) { if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file -Tail 25 | Write-Host } }
    }
}
$oldReuse=[Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
$report=Join-Path $out 'controlled-replay.json'
$settings=@{CA_AO3_CONTROLLED_PERF='1'; CA_AO3_CONTROLLED_REPORT=$report; CA_AO3_COMMIT=$ExpectedCommit}
$prior=@{}
SaveState
try {
    Guard
    Write-Host "Repository: $root | caller: $((Get-Location).Path) | branch: $branch | commit: $ExpectedCommit"
    Write-Host "Evidence directory: $out"
    $env:MSBUILDDISABLENODEREUSE='1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    foreach ($key in $settings.Keys) {
        $prior[$key]=[Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$settings[$key],'Process')
    }
    # One acquisition of bounded real wire on a synthetic approved project, then five replay
    # pairs with the same provider responses. No additional real model requests in replay.
    try {
        RunStage 'controlled-replay' @('test','--project','tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj','--no-build','--filter-class','CodingAssistant.Host.Tests.QualifiedCaptureReplayPerformanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        if (Test-Path -LiteralPath $report) {
            $state.controlledReport=@{path=$report; sha256=(Get-FileHash -LiteralPath $report).Hash}
            SaveState
        }
    }
    if (!(Test-Path -LiteralPath $report)) { throw 'Controlled replay report missing' }
    $r=Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($r.passed -ne $true -or $r.commit -cne $ExpectedCommit -or $r.model -cne $model -or
        $r.digest -cne $digest -or $r.serverVersion -cne '0.40.18' -or $r.rawWirePersisted -ne $false -or
        $r.productionActivation -ne $false -or $r.executionEnabled -ne $false -or
        $r.replayIsLiveInference -ne $false -or $r.actualPairedLivePerformanceEstablished -ne $false -or
        @($r.operationalSamples).Count -ne 5 -or @($r.fullProtocolSamples).Count -ne 5) { throw 'Incomplete controlled replay evidence' }
    Guard
    $state.status='EvidenceCollected'
    $state.marker='AO3_CONTROLLED_REPLAY_EVIDENCE_COMPLETE'
    $state['estimatedProviderNormalizedAddedPercent']=$r.estimatedProviderNormalizedAddedPercent
    $state['estimatedWithinTenPercent']=$r.estimatedWithinTenPercent
    SaveState
    Get-Content -LiteralPath $report -Raw | Write-Host
    Write-Host $state.marker -ForegroundColor Green
    Write-Host 'This is controlled replay evidence only. The original paired live-model performance gate requires explicit disposition.'
} catch {
    $state.status='FailedOrInconclusive'
    $state.marker='AO3_CONTROLLED_REPLAY_EVIDENCE_NOT_ESTABLISHED'
    $state.error=$_.Exception.Message
    SaveState
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Raw | Write-Host }
    $stdout=Join-Path $out 'controlled-replay.stdout.txt'
    if (Test-Path -LiteralPath $stdout) {
        Select-String -LiteralPath $stdout -Pattern '^failed ', 'Assert\.', 'Exception:', 'Expected:', 'Actual:' -Context 0,5 |
            Select-Object -First 12 | ForEach-Object { Write-Host $_.ToString() }
    }
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($key in $prior.Keys) { [Environment]::SetEnvironmentVariable($key,$prior[$key],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
