[CmdletBinding()]
param(
    [switch]$SelfTest,
    [string]$Model,
    [ValidateSet('LeadSoftwareEngineer','QaEngineer')][string]$Role = 'LeadSoftwareEngineer',
    [ValidateRange(1,10)][int]$RepeatsPerFixture = 1,
    [ValidateSet('baseline-v1','diverse-v1')][string]$Suite = 'baseline-v1',
    [ValidateSet('production','explicit-architecture-null-v1')][string]$PromptVariant = 'production'
)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $project = 'tests/CodingAssistant.Phase2.Smoke/CodingAssistant.Phase2.Smoke.csproj'
    if ($SelfTest) {
        dotnet run --configuration Release --project $project -- --r3-recheck self-test
        if ($LASTEXITCODE -ne 0) { throw "R3 model-free harness failed: $LASTEXITCODE" }
        return
    }
    if ([string]::IsNullOrWhiteSpace($Model)) { throw 'Specify the exact installed local Ollama model with -Model.' }
    $status = git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Live qualification requires a clean Git worktree.' }
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Unable to pin Git revision.' }
    $folder = Join-Path $env:LOCALAPPDATA 'CodingAssistant\qualifications'
    $name = 'r3-recheck-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N') + '.json'
    $report = Join-Path $folder $name
    Write-Host "R3 diagnostic report: $report"
    dotnet run --configuration Release --project $project -- --r3-recheck live $Model $Role $RepeatsPerFixture $commit $report $Suite $PromptVariant
    if ($LASTEXITCODE -ne 0) { throw "R3 diagnostic did not meet the fixture oracle or could not complete. Exit: $LASTEXITCODE. Report (if created): $report" }
}
finally { Pop-Location }
