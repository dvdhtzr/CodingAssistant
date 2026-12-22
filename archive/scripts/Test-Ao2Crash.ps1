# Owner-local only: isolated abrupt encrypted-storage process termination qualification.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-f0-9]{40}$')]
    [string] $ExpectedCommit
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory'
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) {
    throw 'Refusing to run outside the dedicated Observatory worktree.'
}
$head = & git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -cne $ExpectedCommit) { throw "Unexpected HEAD: $head" }
$dirty = & git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Worktree is dirty or unavailable.' }
if ($env:OS -ne 'Windows_NT') { throw 'Windows DPAPI qualification required.' }

function Invoke-Checked {
    param([string] $Executable, [string[]] $Arguments)
    Write-Host ">> $Executable $($Arguments -join ' ')"
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $Executable" }
}

Push-Location $v2
try {
    Write-Host "AO2 G1 abrupt storage process termination qualification | commit $head"
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    $priorQualify = [Environment]::GetEnvironmentVariable('CA_AO2_CRASH_QUALIFY', 'Process')
    $priorChild = [Environment]::GetEnvironmentVariable('CA_AO2_CRASH_CHILD', 'Process')
    try {
        $env:CA_AO2_CRASH_QUALIFY = '1'
        $env:CA_AO2_CRASH_CHILD = '0'
        Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
            '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryCrashAcceptanceTests')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO2_CRASH_QUALIFY', $priorQualify, 'Process')
        [Environment]::SetEnvironmentVariable('CA_AO2_CRASH_CHILD', $priorChild, 'Process')
    }
    Write-Host "Commit: $head"
    Write-Host 'AO2_G1_CRASH_PASS' -ForegroundColor Green
} finally {
    Pop-Location
}
