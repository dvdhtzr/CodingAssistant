[CmdletBinding()]
param(
    [ValidateSet('continuous','missing-path','out-of-scope','legacy-review','legacy-review-uncertain')][string]$Scenario='continuous'
)
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $project='tests/CodingAssistant.Phase2.Smoke/CodingAssistant.Phase2.Smoke.csproj'
    $head=git rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read HEAD.' }
    Write-Host "R4 targeted team smoke | $head | $Scenario | no live inference"
    $clock=[Diagnostics.Stopwatch]::StartNew()
    Write-Host 'BUILD START (incremental Release build)'
    dotnet build $project --configuration Release --verbosity minimal
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $LASTEXITCODE" }
    Write-Host ("BUILD COMPLETE | {0:F2}s" -f $clock.Elapsed.TotalSeconds)
    $clock.Restart()
    Write-Host 'FOCUSED TEST START (no rebuild, no restore)'
    dotnet run --no-build --no-restore --configuration Release --project $project -- --r3-recheck team-smoke $Scenario
    if ($LASTEXITCODE -ne 0) { throw "Focused team smoke failed: $LASTEXITCODE" }
    Write-Host ("FOCUSED TEST COMPLETE | {0:F2}s" -f $clock.Elapsed.TotalSeconds)
}
finally { Pop-Location }
