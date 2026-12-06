# Owner-local AO3 Batch 2 Operational Acceptance. No model switching, production activation or generated execution.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$')][string]$BrowserModel,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO3-Operational')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/agent-observatory-ao3'
$model = 'qwen3.5:9b'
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
}

function Invoke-Checked {
    param([string]$Executable, [string[]]$Arguments)
    $command = ">> $Executable $($Arguments -join ' ')"
    Write-Host $command
    Add-Content -LiteralPath $log -Value $command
    $raw = if ($Executable -ieq 'cmd.exe' -and $Arguments.Count -ge 2) { $Arguments[1] } else { $Arguments[0] }
    $stage = $raw -replace '[^A-Za-z0-9_-]', '_'
    $stdout = "$log.$stage.stdout.txt"
    $stderr = "$log.$stage.stderr.txt"
    $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory $v2 `
        -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    try {
        $handle = $process.Handle
        $process.WaitForExit()
        $exitCode = $process.ExitCode
        if ($null -eq $exitCode) { throw "Missing process exit code: $stage" }
    } finally {
        $process.Dispose()
    }
    foreach ($file in @($stdout, $stderr)) {
        Add-Content -LiteralPath $log -Value "Output: $file"
        Get-Content -LiteralPath $file | Add-Content -LiteralPath $log
    }
    Add-Content -LiteralPath $log -Value "Exit code: $exitCode"
    if ($exitCode -ne 0) {
        Write-Host "Failed stage: $stage | exit code: $exitCode" -ForegroundColor Red
        $matches = @(Select-String -LiteralPath $stdout, $stderr `
            -Pattern '^\s*failed ', 'Assert\.', 'Exception:', 'error [A-Z]+[0-9]+:', 'Test run summary:' `
            -Context 0,8)
        if ($matches.Count -gt 0) {
            $matches | Select-Object -First 20 | ForEach-Object { Write-Host $_.ToString() }
        } else {
            Get-Content -LiteralPath $stdout -Tail 60 | Write-Host
            Get-Content -LiteralPath $stderr -Tail 60 | Write-Host
        }
        throw "Command failed ($exitCode): $command. See $stdout and $stderr"
    }
    Get-Content -LiteralPath $stdout -Tail 12 | Write-Host
    Get-Content -LiteralPath $stderr -Tail 12 | Write-Host
}

if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required.' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Invoke-CheckedGit @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard

$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Diagnostics must be outside repository' }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$out = Join-Path $OutputDirectory $ExpectedCommit
New-Item -ItemType Directory -Path $out -ErrorAction Stop | Out-Null

$log = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao3-operational-' + [Guid]::NewGuid().ToString('N') + '.log')
$browserReport = "$log.browser.json"
$state = [ordered]@{
    commit = $ExpectedCommit
    branch = $branch
    status = 'Running'
    marker = $null
    error = $null
    browserReportSha256 = $null
    browserEvidence = $null
}
function SaveState { $state | ConvertTo-Json -Depth 50 | Set-Content -LiteralPath (Join-Path $out 'operational.json') -Encoding UTF8 }
SaveState

Write-Host "AO3 Operational Acceptance | commit $ExpectedCommit | branch $branch | dir $out"
Push-Location $v2
try {
    Guard

    # Standard: format, build, EF consistency check.
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('ef', 'migrations', 'has-pending-model-changes',
        '--project', 'src\CodingAssistant.Infrastructure', '--startup-project', 'src\CodingAssistant.Infrastructure')

    # Frontend: locked install, audit, unit tests, production build.
    Invoke-Checked cmd.exe @('/c', 'npm', 'ci', '--prefix', 'src\CodingAssistant.Host\ClientApp')
    Invoke-Checked cmd.exe @('/c', 'npm', 'run', '--prefix', 'src\CodingAssistant.Host\ClientApp', 'audit:ci')
    Invoke-Checked cmd.exe @('/c', 'npm', 'run', '--prefix', 'src\CodingAssistant.Host\ClientApp', 'test:ci')
    Invoke-Checked cmd.exe @('/c', 'npm', 'run', '--prefix', 'src\CodingAssistant.Host\ClientApp', 'build')

    Guard

    # Deterministic tests: atlas limit, cancellation, and recovery classes.
    Invoke-Checked dotnet @('test', 'tests\CodingAssistant.Agents.Tests\CodingAssistant.Agents.Tests.csproj',
        '--no-build', '--filter',
        'FullyQualifiedName~NativeEngineerLoopTests',
        '--output', 'Detailed', '--no-progress', '--no-ansi')
    Invoke-Checked dotnet @('test', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
        '--no-build', '--filter',
        'FullyQualifiedName~ObservatoryAo3CancellationTests',
        '--output', 'Detailed', '--no-progress', '--no-ansi')

    Guard

    # Full backend regression.
    Invoke-Checked dotnet @('test', 'CodingAssistant.slnx', '--no-build', '--output', 'Detailed', '--no-progress', '--no-ansi')

    Guard

    # Actual-model browser demonstration (Combined / qwen3.5:9b).
    $settings = @{
        CA_AO3_BROWSER = '1'
        CA_AO3_BROWSER_MODEL = $BrowserModel
        CA_AO3_COMMIT = $ExpectedCommit
        CA_AO3_BROWSER_REPORT = $browserReport
    }
    $prior = @{}
    try {
        foreach ($name in $settings.Keys) {
            $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
        }
        Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
            '--no-build', '--filter', 'FullyQualifiedName~QualifiedAo3BrowserTests', '--output', 'Detailed', '--no-progress', '--no-ansi')
    } finally {
        foreach ($name in $prior.Keys) {
            [Environment]::SetEnvironmentVariable($name, $prior[$name], 'Process')
        }
        if (Test-Path -LiteralPath $browserReport) {
            Get-Content -LiteralPath $browserReport -Raw | Write-Host
            Write-Host "Browser qualification report: $browserReport"
        }
    }

    if (!(Test-Path -LiteralPath $browserReport)) { throw 'Browser qualification report missing.' }
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport).Hash
    Copy-Item -LiteralPath $browserReport -Destination (Join-Path $out 'browser.json')
    $e = Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json
    $state.browserEvidence = $e
    if ($e.passed -ne $true -or $e.commit -cne $ExpectedCommit -or $e.mode -cne 'Combined' -or
        $e.sourceWrites -ne 2 -or $e.productionActivation -ne $false -or
        $e.safeAnswerReadback -ne $true -or $e.nativeCallReadback -ne $true -or $e.atlasResultReadback -ne $true) {
        throw 'Browser qualification evidence not established.'
    }

    Guard
    $state.status = 'Passed'
    $state.marker = 'AO3_OPERATIONAL_ACCEPTANCE_PASS'
    SaveState
    Write-Host 'AO3_OPERATIONAL_ACCEPTANCE_PASS' -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.error = $_.Exception.Message
    SaveState
    throw
} finally {
    Pop-Location
    Write-Host "Diagnostic log: $log"
    Write-Host "Evidence directory: $out"
}
