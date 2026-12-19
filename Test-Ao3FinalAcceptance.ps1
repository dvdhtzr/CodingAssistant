# Owner-local AO3 final acceptance evidence collection. This first version deliberately
# does not emit AO3_FINAL_ACCEPTANCE_PASS: actual-model paired cost evidence remains open.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO3-Final')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$web = Join-Path $v2 'src\CodingAssistant.Web'
$branch = 'feature/ao3-final-acceptance'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain')) { throw 'Dirty worktree' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required.' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Diagnostics must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$state = [ordered]@{
    commit = $ExpectedCommit
    branch = $branch
    repository = $root
    status = 'Running'
    marker = $null
    error = $null
    stages = @()
    reports = @{}
    remaining = @('Comparable actual-model streaming/capture overhead','Final evidence review')
}
function SaveState { $state | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath (Join-Path $out 'final-evidence.json') -Encoding UTF8 }
function RunStage([string]$Name,[string]$Executable,[string[]]$Arguments,[string]$Directory) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; command=$Executable; arguments=$Arguments; directory=$Directory; exitCode=$null; seconds=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Write-Host ">> $Name | $Executable $($Arguments -join ' ')"
    SaveState
    $p = $null
    try {
        $p = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory $Directory -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle = $p.Handle
        Write-Host "PID $($p.Id) | $stdout"
        while (!$p.WaitForExit(30000)) {
            Write-Host "$Name elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s"
        }
        $row.exitCode = $p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        $row.seconds = [Math]::Round($timer.Elapsed.TotalSeconds,2)
        SaveState
        foreach ($file in @($stdout,$stderr)) { if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file -Tail 20 | Write-Host } }
        Write-Host "$Name elapsed $($row.seconds)s | exit $($row.exitCode)"
    }
}
function RunQualification([string]$Name,[string]$Class,[hashtable]$Settings,[string]$Report) {
    $prior = @{}
    try {
        foreach ($key in $Settings.Keys) {
            $prior[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
            [Environment]::SetEnvironmentVariable($key,$Settings[$key],'Process')
        }
        RunStage $Name 'dotnet.exe' @('test','--project','tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj','--no-build','--filter-class',$Class,'--output','Detailed','--no-progress','--no-ansi') $v2
    } finally {
        foreach ($key in $prior.Keys) { [Environment]::SetEnvironmentVariable($key,$prior[$key],'Process') }
        if (Test-Path -LiteralPath $Report) {
            $state.reports[$Name] = @{path=$Report; sha256=(Get-FileHash -LiteralPath $Report).Hash}
            SaveState
        }
    }
    if (!(Test-Path -LiteralPath $Report)) { throw "Missing $Name evidence" }
    $r = Get-Content -LiteralPath $Report -Raw | ConvertFrom-Json
    if ($r.passed -ne $true) { throw "$Name quantitative gate failed" }
    Get-Content -LiteralPath $Report -Raw | Write-Host
}
Write-Host "Repository: $root | caller: $((Get-Location).Path) | branch: $branch | commit: $ExpectedCommit"
Write-Host "Evidence: $out"
$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' 'dotnet.exe' @('format','CodingAssistant.slnx','--verify-no-changes') $v2
    RunStage 'build' 'dotnet.exe' @('build','CodingAssistant.slnx') $v2
    RunStage 'backend' 'dotnet.exe' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi') $v2
    RunStage 'ef' 'dotnet.exe' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure') $v2
    RunStage 'npm-ci' 'cmd.exe' @('/d','/c','npm.cmd','ci') $web
    RunStage 'npm-audit-production' 'cmd.exe' @('/d','/c','npm.cmd','audit','--omit=dev') $web
    RunStage 'npm-audit-full' 'cmd.exe' @('/d','/c','npm.cmd','audit') $web
    RunStage 'web-test' 'cmd.exe' @('/d','/c','npm.cmd','test') $web
    RunStage 'web-build' 'cmd.exe' @('/d','/c','npm.cmd','run','build') $web
    RunStage 'web-browser' 'cmd.exe' @('/d','/c','npm.cmd','run','test:browser') $web
    Guard
    $paired = Join-Path $out 'combined-paired.json'
    RunQualification 'combined-paired' 'CodingAssistant.Host.Tests.QualifiedInitialEngineerTests' @{
        CA_AO3_PAIRED='1'; CA_AO3_PAIRED_REPORT=$paired
    } $paired
    $browser = Join-Path $out 'browser-budgets.json'
    RunQualification 'browser-budgets' 'CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests' @{
        CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=(Get-Command node.exe -ErrorAction Stop).Source; CA_AO1_REPORT=$browser
    } $browser
    Guard
    $state.status = 'PartialEvidencePassed'
    $state.marker = 'AO3_FINAL_MODEL_FREE_EVIDENCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host 'AO3 final acceptance remains open: comparable actual-model performance and final evidence review.'
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO3_FINAL_EVIDENCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
