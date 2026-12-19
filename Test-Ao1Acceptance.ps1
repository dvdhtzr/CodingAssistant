# Owner-local only. Run from any terminal, but this script must be in the dedicated
# Observatory worktree and invoked with the exact intended commit. No branch switching.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-f0-9]{40}$')]
    [string] $ExpectedCommit
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$web = Join-Path $v2 'src\CodingAssistant.Web'
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory'
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) {
    throw "Refusing to run outside dedicated Observatory worktree: $root"
}
function Invoke-Checked {
    param([string] $Executable, [string[]] $Arguments)
    Write-Host ">> $Executable $($Arguments -join ' ')"
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Command failed ($LASTEXITCODE): $Executable" }
}
$head = & git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -cne $ExpectedCommit) { throw "Unexpected HEAD: $head (expected $ExpectedCommit)" }
$dirty = & git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Worktree is dirty or git status failed; no changes made.' }
Write-Host "AO1 isolated validation | worktree $root | commit $head"
$node = (Get-Command node.exe -ErrorAction Stop).Source
$report = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao1-acceptance-' + [Guid]::NewGuid().ToString('N') + '.json')
$settings = @{
    CA_AO1_QUALIFY = '1'
    CA_AO1_WEB = $web
    CA_AO1_NODE = $node
    CA_AO1_REPORT = $report
}
$prior = @{}
try {
    # Fail on C# formatting/compilation before repeating frontend dependency work.
    Push-Location $v2
    try {
        Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
        Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    } finally { Pop-Location }

    Push-Location $web
    try {
        Invoke-Checked npm.cmd @('ci')
        Invoke-Checked npm.cmd @('audit', '--omit=dev')
        Invoke-Checked npm.cmd @('audit')
        Invoke-Checked npm.cmd @('run', 'build')
        Invoke-Checked npm.cmd @('test')
        Invoke-Checked npm.cmd @('run', 'test:browser')
    } finally { Pop-Location }

    Push-Location $v2
    try {
        foreach ($name in $settings.Keys) {
            $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
            [Environment]::SetEnvironmentVariable($name, $settings[$name], 'Process')
        }
        try {
            Invoke-Checked dotnet @('test', '--project', 'tests\CodingAssistant.Host.Tests\CodingAssistant.Host.Tests.csproj',
                '--no-build', '--filter-class', 'CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests')
        } finally {
            foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name, $prior[$name], 'Process') }
        }
        if (!(Test-Path $report)) { throw 'Owner-local qualification report missing; test did not run.' }
        $result = Get-Content $report -Raw | ConvertFrom-Json
        if ($result.passed -ne $true) { throw 'One or more AO1 quantitative gates failed.' }
        Write-Host 'AO1_OPERATIONAL_QUANTITATIVE_PASS (model-free, actual host/browser)'
    } finally { Pop-Location }
} finally {
    if (Test-Path $report) {
        Write-Host "AO1 report: $report"
        Get-Content $report -Raw
    } else {
        Write-Host 'No report generated; check command failure above.'
    }
}
