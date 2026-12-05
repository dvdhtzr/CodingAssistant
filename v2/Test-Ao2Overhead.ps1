# Owner-local only: paired deterministic SE workloads; no actual model or generated execution.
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

$report = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao2-overhead-' + [Guid]::NewGuid().ToString('N') + '.json')
$settings = @{
    CA_AO2_OVERHEAD_QUALIFY = '1'
    CA_AO2_REPORT = $report
}
$prior = @{}
function Invoke-Checked {
    param([string] $Executable, [string[]] $Arguments)
    Write-Host ">> $Executable $($Arguments -join ' ')"
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $Executable" }
}
Push-Location $v2
try {
    Write-Host "AO2 paired SE observation overhead qualification | commit $head"
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('test', '--solution', 'CodingAssistant.slnx', '--no-build')
    Invoke-Checked dotnet @('ef', 'migrations', 'has-pending-model-changes',
        '--project', 'src\CodingAssistant.Infrastructure', '--startup-project', 'src\CodingAssistant.Infrastructure')
    Write-Host 'AO2_BACKEND_REGRESSION_PASS' -ForegroundColor Green

    try {
        foreach ($name in $settings.Keys) {
            $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
        }
        Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
            '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryOverheadAcceptanceTests')
    } finally {
        foreach ($name in $prior.Keys) {
            [Environment]::SetEnvironmentVariable($name, $prior[$name], 'Process')
        }
    }
    if (!(Test-Path $report)) { throw 'Overhead qualification report missing.' }
    $result = Get-Content $report -Raw | ConvertFrom-Json
    if ($result.passed -ne $true -or $result.pairs -ne 5 -or
        $result.logging -cne 'NORMAL_HOST_INFORMATION_NO_TEST_TRACE_CAPTURE' -or
        $result.equivalentSourceFingerprint -ne $true -or $result.addedMs -gt $result.allowedMs) {
        throw 'Paired SE overhead qualification not established.'
    }
    Get-Content $report -Raw
    Write-Host 'AO2_SE_OVERHEAD_PASS' -ForegroundColor Green
    Write-Host "Commit: $head"
} finally {
    Pop-Location
    if (Test-Path $report) { Write-Host "Metadata-only report: $report"; Get-Content $report -Raw }

}
