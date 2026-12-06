# Owner-local, disposable AO3 Combined-mode performance comparison.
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
    status='Running'; marker=$null; error=$null; stages=@(); samples=@(); comparisons=@(); preloads=@()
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
function Sample([int]$Pair,[string]$Level) {
    Guard
    $name = "pair-$Pair-$Level"
    # Load the same already-installed model before timing either arm. No prompt or generated response.
    $preload = Invoke-RestMethod 'http://127.0.0.1:11434/api/generate' -Method Post `
        -ContentType 'application/json' -Body (@{model=$model; stream=$false; think=$false; options=@{num_ctx=16384; num_predict=8000; temperature=0.2}} | ConvertTo-Json -Compress) -TimeoutSec 180
    if ($preload.done -ne $true -or $preload.model -cne $model -or
        ![string]::IsNullOrEmpty($preload.response)) { throw "Unexpected preload response for $name" }
    $state.preloads += [ordered]@{sample=$name; totalDuration=$preload.total_duration; loadDuration=$preload.load_duration}
    SaveState
    Guard
    $report = Join-Path $out ($name+'.json')
    $settings = @{
        CA_AO3_ACTUAL='1'; CA_AO3_MODEL=$model; CA_AO3_MODE='Combined'
        CA_AO3_COMMIT=$ExpectedCommit; CA_AO3_REPORT=$report; CA_AO3_PERF_LEVEL=$Level
    }
    $prior=@{}
    try {
        foreach ($key in $settings.Keys) {
            $prior[$key]=[Environment]::GetEnvironmentVariable($key,'Process')
            [Environment]::SetEnvironmentVariable($key,$settings[$key],'Process')
        }
        RunStage $name @('test','--project','tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj','--no-build','--filter-class','CodingAssistant.Host.Tests.QualifiedActualModelTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $prior.Keys) { [Environment]::SetEnvironmentVariable($key,$prior[$key],'Process') }
        if (Test-Path -LiteralPath $report) {
            $state.samples += [ordered]@{pair=$Pair; level=$Level; path=$report; sha256=(Get-FileHash -LiteralPath $report).Hash}
            SaveState
        }
    }
    if (!(Test-Path -LiteralPath $report)) { throw "Missing sample $name" }
    $r = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($r.passed -ne $true -or $r.commit -cne $ExpectedCommit -or $r.model -cne $model -or
        $r.digest -cne $digest -or $r.serverVersion -cne '0.40.18' -or $r.mode -cne 'Combined' -or
        $r.performanceLevel -cne $Level -or $r.workload -cne 'FixedSingleTaskEngineeringPerformance' -or $r.productionActivation -ne $false -or $r.executionEnabled -ne $false -or
        $r.sourceWrites -ne 1 -or $r.sourceProofs -ne 1 -or $r.scriptedEngineerCalls -ne 0 -or
        $r.sourceState -cne 'Generated' -or $r.roundCount -ne 1 -or $r.nativeCompleted -ne 0 -or
        $r.consultations -ne 0 -or $r.rejections -ne 0 -or [string]::IsNullOrWhiteSpace($r.sourceFingerprint) -or
        $r.temperature -ne 0.2 -or $r.numCtx -ne 16384 -or $r.numPredict -ne 8000 -or $r.thinking -ne $false -or
        $r.wallMs -le 0 -or $r.roundCount -ne @($r.providers).Count) { throw "Invalid sample $name" }
    if ($Level -eq 'Operational' -and $r.captures -ne 0) { throw 'Operational capture violation' }
    if ($Level -eq 'FullProtocol') {
        if ($r.captures -le 0 -or $r.safeAnswerReadback -ne $true) { throw 'FullProtocol answer evidence missing' }
        if ($r.nativeCompleted -gt 0 -and ($r.nativeCallReadback -ne $true -or
            $r.nativeContinuationReadback -ne $true -or $r.atlasResultReadback -ne $true)) { throw 'FullProtocol native evidence missing' }
    }
    if ($r.nativeCompleted -ne $r.consultations -or $r.nativeCompleted -ne @($r.providers | Where-Object { $_.outcome -ceq 'NativeToolReturned' }).Count) { throw 'Native round evidence inconsistent' }
    Guard
    return $r
}
function ComparePair($a,$b,[int]$pair) {
    $ar = @($a.providers)
    $br = @($b.providers)
    $asig = ($ar | ForEach-Object { $_.outcome }) -join ','
    $bsig = ($br | ForEach-Object { $_.outcome }) -join ','
    $sameRounds = $ar.Count -eq $br.Count -and $asig -ceq $bsig -and $a.nativeCompleted -eq $b.nativeCompleted -and $a.rejections -eq $b.rejections
    $complete = $true
    $similar = $sameRounds
    $providerA=0.0; $providerB=0.0
    foreach ($r in @($ar+$br)) {
        if ($null -eq $r.completion.totalDuration -or $r.completion.totalDuration -le 0 -or
            $null -eq $r.completion.promptEvalCount -or $null -eq $r.completion.evalCount -or
            $r.wire.streaming -ne $true) { $complete=$false }
    }
    if ($complete) {
        foreach ($r in $ar) { $providerA += $r.completion.totalDuration / 1000000.0 }
        foreach ($r in $br) { $providerB += $r.completion.totalDuration / 1000000.0 }
    }
    if ($complete -and $sameRounds) {
        for ($i=0; $i -lt $ar.Count; $i++) {
            foreach ($field in @('promptEvalCount','evalCount')) {
                $x=[double]$ar[$i].completion.$field
                $y=[double]$br[$i].completion.$field
                if ([Math]::Abs($y-$x) -gt [Math]::Max(8,$x*0.20)) { $similar=$false }
            }
        }
    }
    $raw = 100.0*($b.wallMs-$a.wallMs)/$a.wallMs
    $adjusted = $null
    if ($complete) { $adjusted = 100.0*(($b.wallMs-$providerB)-($a.wallMs-$providerA))/$a.wallMs }
    return [ordered]@{
        pair=$pair; comparable=($sameRounds -and $complete -and $similar -and $a.sourceFingerprint -ceq $b.sourceFingerprint)
        operationalRounds=$asig; fullProtocolRounds=$bsig; sameSourceFingerprint=($a.sourceFingerprint -ceq $b.sourceFingerprint)
        operationalWallMs=$a.wallMs; fullProtocolWallMs=$b.wallMs
        operationalProviderMs=$providerA; fullProtocolProviderMs=$providerB
        rawAddedPercent=$raw; providerAdjustedAddedPercent=$adjusted
    }
}
$oldReuse=[Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
SaveState
try {
    Guard
    Write-Host "Repository: $root | caller: $((Get-Location).Path) | branch: $branch | commit: $ExpectedCommit"
    Write-Host "Evidence directory: $out"
    $env:MSBUILDDISABLENODEREUSE='1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    # Alternating order, fixed three pairs, no retries or replacement of noncomparable samples.
    for ($i=1; $i -le 3; $i++) {
        if ($i % 2 -eq 1) { $a=Sample $i 'Operational'; $b=Sample $i 'FullProtocol' }
        else { $b=Sample $i 'FullProtocol'; $a=Sample $i 'Operational' }
        $state.comparisons += ComparePair $a $b $i
        SaveState
    }
    $valid=@($state.comparisons | Where-Object { $_.comparable })
    if ($valid.Count -ne 3) { throw 'Actual workloads are not comparable: preserve all samples for review' }
    $rawMedian=@($valid.rawAddedPercent | Sort-Object)[1]
    $adjustedMedian=@($valid.providerAdjustedAddedPercent | Sort-Object)[1]
    $state['rawMedianAddedPercent']=$rawMedian
    $state['providerAdjustedMedianAddedPercent']=$adjustedMedian
    # Provider-adjusted values are attribution evidence, not a waiver of the raw elapsed budget.
    if ($rawMedian -gt 10 -or $adjustedMedian -gt 10) { throw 'Actual comparable elapsed budget exceeded' }
    $state.status='Passed'
    $state.marker='AO3_ACTUAL_PERFORMANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status='FailedOrInconclusive'
    $state.marker='AO3_ACTUAL_PERFORMANCE_NOT_ESTABLISHED'
    $state.error=$_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
