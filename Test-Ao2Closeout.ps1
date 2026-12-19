# Owner-local only: production composition, disposable data, full regression and actual local SE.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-f0-9]{40}$')]
    [string] $ExpectedCommit,
    [Parameter(Mandatory = $true)]
    [string] $Model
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

$web = Join-Path $v2 'src\CodingAssistant.Web'
$node = (Get-Command node.exe -ErrorAction Stop).Source
$report = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao2-production-live-' + [Guid]::NewGuid().ToString('N') + '.json')
$settings = @{
    CA_AO2_LIVE = '0'
    CA_AO2_PROTECTED_LIVE = '0'
    CA_AO2_PRODUCTION_LIVE = '1'
    CA_AO2_MODEL = $Model
    CA_AO2_WEB = $web
    CA_AO2_NODE = $node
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
    if ($env:OS -ne 'Windows_NT') { throw 'Windows protected recording qualification required.' }
    Write-Host "AO2 production closeout | commit $head | model $Model"
    $priorOverhead = [Environment]::GetEnvironmentVariable('CA_AO2_PRODUCTION_OVERHEAD', 'Process')
    try {
        $env:CA_AO2_PRODUCTION_OVERHEAD = '1'
        & (Join-Path $v2 'Test-Ao2Overhead.ps1') -ExpectedCommit $ExpectedCommit
        if ($LASTEXITCODE -ne 0) { throw 'Backend regression/production Operational overhead gate failed.' }
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO2_PRODUCTION_OVERHEAD', $priorOverhead, 'Process')
    }
    Push-Location $web
    try {
        Invoke-Checked npm.cmd @('ci')
        Invoke-Checked npm.cmd @('audit', '--omit=dev')
        Invoke-Checked npm.cmd @('audit')
        Invoke-Checked npm.cmd @('test')
        Invoke-Checked npm.cmd @('run', 'build')
        Invoke-Checked npm.cmd @('run', 'test:browser')
    } finally { Pop-Location }

    try {
        foreach ($name in $settings.Keys) {
            $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
        }
        Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
            '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryActualEngineerTests')
    } finally {
        foreach ($name in $prior.Keys) {
            [Environment]::SetEnvironmentVariable($name, $prior[$name], 'Process')
        }
    }
    if (!(Test-Path $report)) { throw 'Actual SE qualification report missing.' }
    $result = Get-Content $report -Raw | ConvertFrom-Json
    if ($result.passed -ne $true -or $result.model -cne $Model -or
        $result.classification -cne 'ACTUAL_LOCAL_SE_PRODUCTION_COMPOSITION' -or
        $result.explicitProjectConsent -ne $true -or $result.productionRegistration -ne $true -or
        $result.browserCorrelation -ne $true -or $result.captureCount -lt 5) {
        throw 'Actual production composition and protected browser correlation not established.'
    }
    Get-Content $report -Raw
    Write-Host 'AO2_PRODUCTION_CLOSEOUT_PASS' -ForegroundColor Green
    Write-Host "Commit: $head"
} finally {
    Pop-Location
    if (Test-Path $report) { Write-Host "Metadata-only report: $report" }
    if (Test-Path ($report + '.input.json')) { Remove-Item ($report + '.input.json') -Force }
}
