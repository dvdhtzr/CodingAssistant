# Owner-local only: isolated qualification of hosted cleanup restart, bounded lifecycle and all preceding gates.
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
    Write-Host "AO2 G1 hosted cleanup lifecycle qualification | commit $head"
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Application.Tests\CodingAssistant.Application.Tests.csproj',
        '--no-build', '--filter-class', 'CodingAssistant.Application.Tests.ObservatoryReadbackSanitizerTests')
    Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
        '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryProtectedTransportTests')
    Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
        '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryRecordingTests')

    Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
        '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryPolicyControlTests')

    Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Infrastructure.Tests\CodingAssistant.Infrastructure.Tests.csproj',
        '--no-build', '--filter-class', 'CodingAssistant.Infrastructure.Tests.ObservatoryCapturePersistenceTests')

    Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
        '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryCleanupWorkerTests')

    Push-Location (Join-Path $v2 'src\CodingAssistant.Web')
    try {
        Invoke-Checked npm.cmd @('ci')
        Invoke-Checked npm.cmd @('audit', '--omit=dev')
        Invoke-Checked npm.cmd @('audit')
        Invoke-Checked npm.cmd @('test')
        Invoke-Checked npm.cmd @('run', 'build')
        Invoke-Checked npm.cmd @('run', 'test:browser')
    } finally { Pop-Location }

    & (Join-Path $v2 'Test-Ao2Overhead.ps1') -ExpectedCommit $ExpectedCommit
    if ($LASTEXITCODE -ne 0) { throw 'Full backend/EF/overhead qualification failed.' }
    Write-Host "Commit: $head"
    Write-Host 'AO2_G1_LIFECYCLE_PASS' -ForegroundColor Green
} finally {
    Pop-Location
}
