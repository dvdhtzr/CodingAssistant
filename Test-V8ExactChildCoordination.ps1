# Windows-only generation and model-free qualification of the V8 exact-child coordination receipt and session state schema.
# Publishing is limited to the three EF-generated migration files on the feature branch.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [switch]$PublishGeneratedMigration,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ExactChildCoordination')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-exact-child-continuation'
$prefix = 'v2/src/CodingAssistant.Infrastructure/Persistence/Migrations/'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard([string]$Commit) {
    if ((Git @('rev-parse','HEAD')) -cne $Commit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain','--untracked-files=all')) { throw 'Dirty worktree' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard $ExpectedCommit
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' })
if ($optIns.Count -gt 0) { throw "Unset explicit CA_ opt-in flags before model-free validation: $($optIns.Name -join ', ')" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Evidence must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$state = [ordered]@{baseCommit=$ExpectedCommit; testedCommit=$null; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); migrationFiles=@(); migrationPublished=$false; executionEnabled=$false; actualInferenceRequested=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'exact-child-coordination-evidence.json') -Encoding UTF8 }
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
        $p = Start-Process -FilePath 'dotnet.exe' -ArgumentList $Arguments -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "$Name elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s" }
        $row.exitCode = $p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        $row.seconds = [Math]::Round($timer.Elapsed.TotalSeconds,2)
        SaveState
        foreach ($file in @($stdout,$stderr)) {
            if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file -Tail 25 | Write-Host }
        }
        if ($row.exitCode -ne 0 -and (Test-Path -LiteralPath $stdout)) {
            Select-String -LiteralPath $stdout -Pattern '^\s*failed ', 'Assert\.', 'error [A-Z]+[0-9]+:', 'Exception:' -Context 0,5 |
                Select-Object -First 20 | ForEach-Object { Write-Host $_.ToString() }
        }
    }
}
function MigrationPaths {
    $entries = @(Git @('status','--porcelain','--untracked-files=all'))
    $paths = @($entries | ForEach-Object { $_.Substring(3) })
    $snapshot = $prefix+'AppDbContextModelSnapshot.cs'
    $migration = @($paths | Where-Object { $_ -match ('^'+[regex]::Escape($prefix)+'\d{14}_V8ExactChildCoordination\.cs$') })
    $designer = @($paths | Where-Object { $_ -match ('^'+[regex]::Escape($prefix)+'\d{14}_V8ExactChildCoordination\.Designer\.cs$') })
    if ($paths.Count -ne 3 -or $migration.Count -ne 1 -or $designer.Count -ne 1 -or $paths -cnotcontains $snapshot -or
        $designer[0] -cne ($migration[0] -replace '\.cs$','.Designer.cs')) {
        throw "Unexpected generated changes: $($entries -join '; ')"
    }
    $paths | Sort-Object
}
$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
Write-Host "Repository: $root | branch: $branch | base: $ExpectedCommit"
Write-Host "Evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    # No actual Ollama/qualified runtime flags are set by this launcher.
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build-before-migration' @('build','CodingAssistant.slnx')
    Guard $ExpectedCommit
    RunStage 'generate-migration' @('ef','migrations','add','V8ExactChildCoordination','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--output-dir','Persistence\Migrations','--no-build')
    $paths = @(MigrationPaths)
    $state.migrationFiles = @($paths | ForEach-Object { @{path=$_; sha256=(Get-FileHash -LiteralPath (Join-Path $root $_)).Hash} })
    SaveState
    RunStage 'format-generated' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build-generated' @('build','CodingAssistant.slnx')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    if ((@(MigrationPaths) -join '|') -cne ($paths -join '|')) { throw 'Generated file set changed' }
    foreach ($file in $state.migrationFiles) {
        if ((Get-FileHash -LiteralPath (Join-Path $root $file.path)).Hash -cne $file.sha256) { throw 'Generated migration bytes changed' }
    }
    if ($PublishGeneratedMigration) {
        # Publish only generated schema to the draft feature PR, before regression so a failure
        # can be investigated remotely without asking the owner to paste migration files.
        Git @('fetch','origin',$branch) | Out-Host
        if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit -or (Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'Branch changed during generation' }
        Git (@('add','--') + $paths) | Out-Host
        $staged = @(Git @('diff','--cached','--name-only') | Sort-Object)
        if (($staged -join '|') -cne ($paths -join '|')) { throw 'Unexpected staged files' }
        Git @('commit','-m','db(v8): generate exact child coordination migration') | Out-Host
        $state.testedCommit = Git @('rev-parse','HEAD')
        Guard $state.testedCommit
        Git @('push','origin',"HEAD:refs/heads/$branch") | Out-Host
        $state.migrationPublished = $true
        SaveState
    } else {
        Write-Host 'Generated schema remains local; no commit/push requested.'
    }
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    if ($PublishGeneratedMigration) { Guard $state.testedCommit }
    $state.status = 'Passed'
    $state.marker = 'V8_EXACT_CHILD_HANDOFF_PASS'
    SaveState
    Write-Host "Validated commit: $($state.testedCommit)"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_EXACT_CHILD_HANDOFF_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    Git @('status','--short') | Out-Host
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
