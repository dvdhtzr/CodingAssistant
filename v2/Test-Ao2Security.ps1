# Owner-local only: isolated final negative security regression and protected capture cost characterization.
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
    Write-Host "AO2 G1 negative security and capture cost characterization | commit $head"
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
    $report = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao2-capture-perf-' + [Guid]::NewGuid().ToString('N') + '.json')
    $priorQualify = [Environment]::GetEnvironmentVariable('CA_AO2_CAPTURE_PERF', 'Process')
    $priorReport = [Environment]::GetEnvironmentVariable('CA_AO2_CAPTURE_REPORT', 'Process')
    try {
        $env:CA_AO2_CAPTURE_PERF = '1'
        $env:CA_AO2_CAPTURE_REPORT = $report
        Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
            '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryOverheadAcceptanceTests')
        if (!(Test-Path $report)) { throw 'Protected capture characterization report missing.' }
        $result = Get-Content $report -Raw | ConvertFrom-Json
        if ($result.classification -cne 'MODEL_FREE_THREE_MODE_CAPTURE_COST_CHARACTERIZATION' -or
            $result.runsPerMode -ne 5 -or $result.equivalentSourceFingerprint -ne $true -or
            $result.modes.Count -ne 3) { throw 'Protected capture characterization incomplete.' }
        Get-Content $report -Raw
        Write-Host "Metadata-only report: $report"
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO2_CAPTURE_PERF', $priorQualify, 'Process')
        [Environment]::SetEnvironmentVariable('CA_AO2_CAPTURE_REPORT', $priorReport, 'Process')
    }
    Write-Host "Commit: $head"
    Write-Host 'AO2_G1_SECURITY_FIXTURES_PASS' -ForegroundColor Green
} finally {
    Pop-Location
}
