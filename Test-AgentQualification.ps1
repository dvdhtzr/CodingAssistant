[CmdletBinding()]
param(
    [switch]$SelfTest,
    [string]$Model,
    [ValidateSet('LeadSoftwareEngineer','QaEngineer','TechnicalLead','SoftwareEngineer','SolutionArchitect','ProductOwner')][string]$Role = 'LeadSoftwareEngineer',
    [ValidateRange(1,10)][int]$RepeatsPerFixture = 1,
    [ValidateSet('baseline-v1','diverse-v1')][string]$Suite = 'baseline-v1',
    [ValidateSet('production','explicit-architecture-null-v1')][string]$PromptVariant = 'production',
    [ValidateSet('recheck','file-review','coordination','root-cause','generation','repair','plan','architecture','interview','specification')][string]$Operation = 'recheck'
)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $project = 'tests/CodingAssistant.Phase2.Smoke/CodingAssistant.Phase2.Smoke.csproj'
    if ($Operation -ne 'recheck' -and ($PromptVariant -ne 'production' -or $Suite -ne 'baseline-v1')) {
        throw 'This operation uses its fixed suite and production prompt; do not specify recheck variants.'
    }
    if ($Operation -eq 'coordination' -and $PSBoundParameters.ContainsKey('Role') -and $Role -ne 'TechnicalLead') {
        throw 'Coordination is a Technical Lead operation.'
    }
    if ($Operation -notin @('coordination','root-cause','plan') -and $Role -eq 'TechnicalLead') {
        throw 'Select -Operation coordination or root-cause for TechnicalLead.'
    }
    if ($Operation -eq 'root-cause' -and $Role -eq 'QaEngineer') {
        throw 'Root cause uses TechnicalLead or LeadSoftwareEngineer.'
    }
    if ($Operation -in @('generation','repair') -and $PSBoundParameters.ContainsKey('Role') -and $Role -ne 'SoftwareEngineer') {
        throw 'Generation and repair are Software Engineer operations.'
    }
    if ($Role -eq 'SoftwareEngineer' -and $Operation -notin @('generation','repair')) {
        throw 'Select generation or repair for SoftwareEngineer.'
    }
    if ($Operation -eq 'plan' -and $PSBoundParameters.ContainsKey('Role') -and $Role -ne 'TechnicalLead') { throw 'Plan is a Technical Lead operation.' }
    if ($Operation -eq 'architecture' -and $PSBoundParameters.ContainsKey('Role') -and $Role -ne 'SolutionArchitect') { throw 'Architecture is a Solution Architect operation.' }
    if ($Role -eq 'SolutionArchitect' -and $Operation -ne 'architecture') { throw 'Select architecture for SolutionArchitect.' }
    if ($Operation -in @('interview','specification') -and $PSBoundParameters.ContainsKey('Role') -and $Role -ne 'ProductOwner') { throw 'Interview and specification are Product Owner operations.' }
    if ($Role -eq 'ProductOwner' -and $Operation -notin @('interview','specification')) { throw 'Select interview or specification for ProductOwner.' }
    if ($SelfTest) {
        $mode = if ($Operation -in @('interview','specification')) { 'discovery-self-test' } elseif ($Operation -in @('plan','architecture')) { 'planning-self-test' } elseif ($Operation -in @('generation','repair')) { 'source-self-test' } elseif ($Operation -eq 'root-cause') { 'root-cause-self-test' } elseif ($Operation -eq 'coordination') { 'coordination-self-test' } elseif ($Operation -eq 'file-review') { 'file-review-self-test' } else { 'self-test' }
        dotnet run --configuration Release --project $project -- --r3-recheck $mode
        if ($LASTEXITCODE -ne 0) { throw "R3 model-free harness failed: $LASTEXITCODE" }
        return
    }
    if ([string]::IsNullOrWhiteSpace($Model)) { throw 'Specify the exact installed local Ollama model with -Model.' }
    $status = git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Live qualification requires a clean Git worktree.' }
    $commit = git rev-parse HEAD
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[0-9a-f]{40}$') { throw 'Unable to pin Git revision.' }
    $folder = Join-Path $env:LOCALAPPDATA 'CodingAssistant\qualifications'
    $name = "r3-$Operation-" + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '-' + [Guid]::NewGuid().ToString('N') + '.json'
    $report = Join-Path $folder $name
    Write-Host "R3 diagnostic report: $report"
    if ($Operation -in @('interview','specification')) {
        dotnet run --configuration Release --project $project -- --r3-recheck discovery-live $Model $Operation $RepeatsPerFixture $commit $report
    } elseif ($Operation -in @('plan','architecture')) {
        dotnet run --configuration Release --project $project -- --r3-recheck planning-live $Model $Operation $RepeatsPerFixture $commit $report
    } elseif ($Operation -in @('generation','repair')) {
        dotnet run --configuration Release --project $project -- --r3-recheck source-live $Model $Operation $RepeatsPerFixture $commit $report
    } elseif ($Operation -eq 'root-cause') {
        dotnet run --configuration Release --project $project -- --r3-recheck root-cause-live $Model $Role $RepeatsPerFixture $commit $report
    } elseif ($Operation -eq 'coordination') {
        dotnet run --configuration Release --project $project -- --r3-recheck coordination-live $Model $RepeatsPerFixture $commit $report
    } elseif ($Operation -eq 'file-review') {
        dotnet run --configuration Release --project $project -- --r3-recheck file-review-live $Model $Role $RepeatsPerFixture $commit $report
    } else {
        dotnet run --configuration Release --project $project -- --r3-recheck live $Model $Role $RepeatsPerFixture $commit $report $Suite $PromptVariant
    }
    if ($LASTEXITCODE -ne 0) { throw "R3 diagnostic did not meet the fixture oracle or could not complete. Exit: $LASTEXITCODE. Report (if created): $report" }
}
finally { Pop-Location }
