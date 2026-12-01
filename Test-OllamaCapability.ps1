[CmdletBinding()]
param(
    [switch]$SelfTest,
    [string]$Model,
    [ValidateRange(1,10)][int]$RepeatsPerFixture = 1,
    [ValidateSet('capability-v1','nullable-v1')][string]$Suite = 'capability-v1'
)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $project = 'tests/CodingAssistant.Phase2.Smoke/CodingAssistant.Phase2.Smoke.csproj'
    if ($SelfTest) {
        dotnet run --configuration Release --project $project -- --r3-recheck capability-self-test
        if ($LASTEXITCODE -ne 0) { throw "R3 capability self-test failed: $LASTEXITCODE" }
        return
    }
    if ([string]::IsNullOrWhiteSpace($Model)) { throw 'Specify exact installed local Ollama model with -Model.' }
    $status = git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Live probe requires a clean Git worktree.' }
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Unable to pin Git revision.' }
    $folder = Join-Path $env:LOCALAPPDATA 'CodingAssistant\qualifications'
    $name = 'r3-capability-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N') + '.json'
    $report = Join-Path $folder $name
    Write-Host "R3 capability report: $report"
    dotnet run --configuration Release --project $project -- --r3-recheck capability-live $Model $RepeatsPerFixture $commit $report $Suite
    if ($LASTEXITCODE -ne 0) { throw "R3 capability probe did not meet every fixture check. Exit: $LASTEXITCODE. Report (if created): $report" }
}
finally { Pop-Location }
