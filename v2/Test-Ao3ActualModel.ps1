# Explicit owner-local actual Ollama qualification. Disposable fixtures only.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-f0-9]{40}$')]
    [string] $ExpectedCommit,
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory'
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows qualification required.' }
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) {
    throw 'Refusing to run outside the dedicated Observatory worktree.'
}
$head = & git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -cne $ExpectedCommit) { throw "Unexpected HEAD: $head" }
$dirty = & git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Worktree is dirty or unavailable.' }
$log = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao3-actual-model-' + [Guid]::NewGuid().ToString('N') + '.log')

function Invoke-Checked {
    param([string] $Executable, [string[]] $Arguments)
    # All arguments below are fixed, whitespace-free tokens. Redirect the native
    # process handles, rather than relying on PowerShell to capture console output.
    $command = ">> $Executable $($Arguments -join ' ')"
    Write-Host $command
    Add-Content -LiteralPath $log -Value $command
    $stage = if ($Executable -eq 'cmd.exe') { ('npm-' + (($Arguments[3..($Arguments.Count - 1)] -join '-') -replace '[^a-zA-Z0-9_-]', '-')) } else { $Arguments[0] }
    $stdout = "$log.$stage.stdout.txt"
    $stderr = "$log.$stage.stderr.txt"
    $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory (Get-Location).Path `
        -NoNewWindow -Wait -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $exitCode = $process.ExitCode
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

Push-Location $v2
try {
    Write-Host "AO3 actual model | commit $head | $Model | $Mode"
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('ef', 'migrations', 'has-pending-model-changes',
        '--project', 'src\CodingAssistant.Infrastructure', '--startup-project', 'src\CodingAssistant.Infrastructure')
)]
    [string] $Model,
    [Parameter(Mandatory = $true)]
    [ValidateSet('Combined', 'Streaming', 'Native')]
    [string] $Mode
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory'
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows qualification required.' }
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) {
    throw 'Refusing to run outside the dedicated Observatory worktree.'
}
$head = & git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -cne $ExpectedCommit) { throw "Unexpected HEAD: $head" }
$dirty = & git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Worktree is dirty or unavailable.' }
$log = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao3-actual-model-' + [Guid]::NewGuid().ToString('N') + '.log')

function Invoke-Checked {
    param([string] $Executable, [string[]] $Arguments)
    # All arguments below are fixed, whitespace-free tokens. Redirect the native
    # process handles, rather than relying on PowerShell to capture console output.
    $command = ">> $Executable $($Arguments -join ' ')"
    Write-Host $command
    Add-Content -LiteralPath $log -Value $command
    $stage = if ($Executable -eq 'cmd.exe') { ('npm-' + (($Arguments[3..($Arguments.Count - 1)] -join '-') -replace '[^a-zA-Z0-9_-]', '-')) } else { $Arguments[0] }
    $stdout = "$log.$stage.stdout.txt"
    $stderr = "$log.$stage.stderr.txt"
    $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory (Get-Location).Path `
        -NoNewWindow -Wait -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $exitCode = $process.ExitCode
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

Push-Location $v2
try {
    Write-Host "AO3 protected qualified protocol | commit $head"
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('test', '--solution', 'CodingAssistant.slnx', '--no-build', '--output', 'Detailed', '--no-progress', '--no-ansi')
    Invoke-Checked dotnet @('ef', 'migrations', 'has-pending-model-changes',
        '--project', 'src\CodingAssistant.Infrastructure', '--startup-project', 'src\CodingAssistant.Infrastructure')
    $report = "$log.actual.json"
    $settings = @{
        CA_AO3_ACTUAL = '1'
        CA_AO3_MODEL = $Model
        CA_AO3_MODE = $Mode
        CA_AO3_COMMIT = $head
        CA_AO3_REPORT = $report
    }
    $prior = @{}
    try {
        foreach ($name in $settings.Keys) {
            $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
        }
        Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
            '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.QualifiedActualModelTests', '--output', 'Detailed', '--no-progress', '--no-ansi')
    } finally {
        foreach ($name in $prior.Keys) {
            [Environment]::SetEnvironmentVariable($name, $prior[$name], 'Process')
        }
        if (Test-Path -LiteralPath $report) {
            Get-Content -LiteralPath $report -Raw | Write-Host
            Write-Host "Metadata-only qualification report: $report"
        }
    }
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual qualification report missing.' }
    $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($result.passed -ne $true -or $result.commit -cne $head -or $result.model -cne $Model -or
        $result.mode -cne $Mode -or $result.sourceWrites -ne 2 -or $result.sourceProofs -ne 2 -or
        $result.scriptedEngineerCalls -ne 0 -or $result.productionActivation -ne $false) {
        throw 'Actual model qualification not established.'
    }
    Write-Host ('AO3_ACTUAL_' + $Mode.ToUpperInvariant() + '_PASS') -ForegroundColor Green
} finally {
    Pop-Location
    Write-Host "Diagnostic log: $log"
}
