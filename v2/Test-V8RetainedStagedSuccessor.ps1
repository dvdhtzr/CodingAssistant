# Prepare is model-free and read-only against retained evidence. Repair requires a separate exact owner confirmation.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidateSet('Prepare','Repair')][string]$Phase = 'Prepare',
    [string]$Confirmation,
    [string]$PreviewReport
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$branch = 'feature/v8-actual-candidate-qualification'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$' -or
    (Git @('branch','--show-current')) -cne $branch -or (Git @('rev-parse','HEAD')) -cne $ExpectedCommit -or
    (Git @('status','--porcelain','--untracked-files=all'))) { throw 'Expected clean qualification branch/commit required' }
if (@(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' }).Count -ne 0 -or
    (Test-Path Env:CA_BEHAVIORAL_DRIVER_PINS_JSON)) { throw 'Clear existing qualification opt-ins first' }
if ($Phase -ceq 'Prepare' -and ($Confirmation -or $PreviewReport)) { throw 'Prepare cannot receive authority' }
if ($Phase -ceq 'Repair') {
    if ($Confirmation -cnotmatch '^AUTHORIZE RETAINED STAGED SUCCESSOR [a-f0-9]{64}
$out = Join-Path $base ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$report = Join-Path (Join-Path $out 'private-successor') 'staged-successor.json'
$values = @{
    CA_V8_STAGED_SUCCESSOR = '1'
    CA_V8_STAGED_SUCCESSOR_PHASE = $Phase
    CA_V8_STAGED_SUCCESSOR_CONFIRMATION = $Confirmation
    CA_V8_STAGED_SUCCESSOR_PREVIEW = $PreviewReport
    CA_V8_REPORT = $report
    CA_V8_COMMIT = $ExpectedCommit
}
$previous = @{}
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Write-Host "Evidence directory: $out"
Push-Location $PSScriptRoot
try {
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    if ($Phase -ceq 'Prepare') {
        & dotnet.exe test --solution CodingAssistant.slnx --no-build --no-progress --no-ansi
        if ($LASTEXITCODE -ne 0) { throw 'Backend regression failed' }
        & dotnet.exe ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --no-build
        if ($LASTEXITCODE -ne 0) { throw 'EF consistency failed' }
    }
    foreach ($key in $values.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$values[$key],'Process')
    }
    & dotnet.exe test --project tests/CodingAssistant.Host.Tests --no-build --filter Actual_retained_staged_successor_preparation_or_qualification --output Detailed --no-progress --no-ansi
    if ($LASTEXITCODE -ne 0) { throw 'Staged successor phase failed' }
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing successor report' }
    $data = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($data.commit -cne $ExpectedCommit -or $data.phase -cne $Phase -or $data.version -cne 'retained-staged-successor-v1' -or
        $data.passed -ne $true -or $data.executionEnabled -ne $false -or $data.generatedSourceExecuted -ne $false -or
        $data.runtimeQualified -ne $false -or $data.productAccepted -ne $false) { throw 'Incomplete successor evidence' }
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit -or (Git @('status','--porcelain','--untracked-files=all'))) { throw 'Worktree changed' }
    if ($Phase -ceq 'Prepare') {
        if ($data.stage -cne 'AwaitingExactSuccessorAuthorization' -or $data.repairAuthorized -ne $false -or
            $data.repairAdmitted -ne $false -or $data.repairRecheckAdmitted -ne $false -or
            $data.confirmation -cnotmatch '^AUTHORIZE RETAINED STAGED SUCCESSOR [a-f0-9]{64}$') { throw 'Invalid preview' }
        Write-Host 'V8_RETAINED_STAGED_SUCCESSOR_PREPARATION_PASS' -ForegroundColor Green
        Write-Host "Private preview: $report"
        Write-Host $data.confirmation
    } else {
        if ($data.stage -cne 'CompleteStagedSourceOnlyRepair' -or $data.repairAuthorized -ne $true -or
            $data.confirmation -cne $Confirmation -or $data.repairAdmitted -ne $true -or $data.repairRecheckAdmitted -ne $true -or
            $data.sourceBuildPreflightPassed -ne $true -or $data.independentRecheckPassed -ne $true -or
            $data.historicalSourceReadbackPassed -ne $true -or $data.childEvidence.stageReceipts.Count -ne 2) { throw 'Incomplete qualification' }
        Write-Host 'V8_RETAINED_STAGED_SUCCESSOR_REPAIR_PASS' -ForegroundColor Green
        $data | Select-Object commit,stage,repairCycleId,childRunId,recheckId,sourceBuildPreflightPassed,independentRecheckPassed,historicalSourceReadbackPassed,executionEnabled | Format-List
        Write-Host "Private result: $report"
    }
} catch {
    Write-Host "V8_RETAINED_STAGED_SUCCESSOR_$($Phase.ToUpperInvariant())_FAIL" -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,phase,stage,failureType,failureCode,repairAuthorized,repairAdmitted,repairCycleId,childRunId,repairJobState,repairJobError,sourcePreflight,recheckId,recheckJobState,recheckJobError,failureSourceFrames,elapsedMs | Format-List
        Write-Host "Private report: $report"
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
}
 -or
        !$PreviewReport -or !(Test-Path -LiteralPath $PreviewReport -PathType Leaf)) { throw 'Exact validated preview and owner confirmation required' }
    $PreviewReport = (Resolve-Path -LiteralPath $PreviewReport).Path
    $preview = Get-Content -LiteralPath $PreviewReport -Raw | ConvertFrom-Json
    if ($preview.commit -cne $ExpectedCommit -or $preview.phase -cne 'Prepare' -or
        $preview.stage -cne 'AwaitingExactSuccessorAuthorization' -or $preview.passed -ne $true -or
        $preview.confirmation -cne $Confirmation -or $preview.repairAdmitted -ne $false) { throw 'Preview mismatch' }
}
$base = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-RetainedRepair'
$out = Join-Path $base ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$report = Join-Path (Join-Path $out 'private-readback') 'failed-repair-readback.json'
$values = @{
    CA_V8_FAILED_REPAIR_READBACK = '1'
    CA_V8_REPORT = $report
    CA_V8_COMMIT = $ExpectedCommit
}
$previous = @{}
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Write-Host "Evidence directory: $out"
Push-Location $PSScriptRoot
try {
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    & dotnet.exe test --solution CodingAssistant.slnx --no-build --no-progress --no-ansi
    if ($LASTEXITCODE -ne 0) { throw 'Backend regression failed' }
    & dotnet.exe ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --no-build
    if ($LASTEXITCODE -ne 0) { throw 'EF consistency failed' }
    foreach ($key in $values.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$values[$key],'Process')
    }
    & dotnet.exe test --project tests/CodingAssistant.Host.Tests --no-build --filter Actual_failed_retained_two_file_repair_readonly_inventory --output Detailed --no-progress --no-ansi
    if ($LASTEXITCODE -ne 0) { throw 'Read-only failed repair inventory failed' }
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing inventory report' }
    $data = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($data.commit -cne $ExpectedCommit -or $data.passed -ne $true -or
        $data.childSourceWrites -ne 0 -or $data.childSourceProvenance -ne 0 -or $data.rechecks -ne 0 -or
        $data.parentAndPriorGenerationsIntact -ne $true -or $data.executionEnabled -ne $false) { throw 'Incomplete readback' }
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit -or (Git @('status','--porcelain','--untracked-files=all'))) { throw 'Worktree changed' }
    Get-Content -LiteralPath $report -Raw | Write-Host
    Write-Host 'V8_STAGED_REPAIR_FOUNDATION_PASS' -ForegroundColor Green
    Write-Host "Private readback: $report"
} catch {
    Write-Host 'V8_STAGED_REPAIR_FOUNDATION_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
}
