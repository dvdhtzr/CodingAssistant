# Exact owner-authorized retained repair and independent recheck. No candidate execution.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][ValidatePattern('^AUTHORIZE RETAINED TWO-FILE REPAIR [a-f0-9]{64}$')][string]$Confirmation
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$branch = 'feature/v8-actual-candidate-qualification'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$' -or
        (Git @('branch','--show-current')) -cne $branch -or (Git @('rev-parse','HEAD')) -cne $ExpectedCommit -or
        (Git @('status','--porcelain','--untracked-files=all'))) { throw 'Expected clean qualification branch/commit required' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
if (@(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' }).Count -ne 0 -or
    (Test-Path Env:CA_BEHAVIORAL_DRIVER_PINS_JSON)) { throw 'Clear existing qualification opt-ins first' }
$base = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-RetainedRepair'
$matchingReports = @(
    Get-ChildItem -LiteralPath $base -Recurse -File -Filter 'repair-proposal.json' |
        ForEach-Object {
            $item = Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
            if ($item.commit -ceq 'ea46f2f51fa497c624188facde944a92f9dde2d5' -and
                $item.stage -ceq 'AwaitingExactTwoFileAuthorization' -and $item.passed -eq $true -and
                $item.triagePreview.confirmation -ceq $Confirmation) { $_.FullName }
        }
)
if ($matchingReports.Count -ne 1) { throw 'Exactly one validated matching triage report required; do not regenerate it' }
$out = Join-Path $base ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$report = Join-Path (Join-Path $out 'private-repair') 'repair-result.json'
$values = @{
    CA_V8_RETAINED_TWO_FILE_REPAIR = '1'
    CA_V8_RETAINED_REPAIR_CONFIRMATION = $Confirmation
    CA_V8_RETAINED_TRIAGE_REPORT = $matchingReports[0]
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
    $stdout = Join-Path $out 'review.stdout.txt'
    $stderr = Join-Path $out 'review.stderr.txt'
    $testArgs = @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',
        'Actual_retained_two_file_repair_and_recheck_without_execution','--output','Detailed','--no-progress','--no-ansi')
    $p = Start-Process -FilePath dotnet.exe -ArgumentList $testArgs -WorkingDirectory $PSScriptRoot -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    try {
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) {
            if (Test-Path -LiteralPath $report) {
                try {
                    $status = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
                    Write-Host "Stage: $($status.stage) | elapsed $($status.elapsedMs) ms"
                } catch { Write-Host 'Report update in progress' }
            } else { Write-Host 'Review test starting' }
        }
        $exit = $p.ExitCode
    } finally { $p.Dispose() }
    if ($exit -ne 0) { throw "Retained repair review failed: exit $exit" }
    if (!(Test-Path -LiteralPath $report)) { throw 'Review report missing' }
    $data = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($data.commit -cne $ExpectedCommit -or $data.version -cne 'retained-two-file-repair-result-v1' -or
        $data.projectId -cne '64073600ac923156eba457128a6d34ff' -or $data.parentRunId -cne 'b173d806c2b32ffe2694a87738452bfd' -or
        $data.passed -ne $true -or $data.stage -cne 'CompleteSourceOnlyRepair' -or
        $data.authorization.confirmation -cne $Confirmation -or
        $data.repairAdmitted -ne $true -or $data.repairAuthorized -ne $true -or
        $data.repairRecheckAdmitted -ne $true -or $data.sourceBuildPreflightPassed -ne $true -or
        $data.independentRecheckPassed -ne $true -or $data.historicalSourceReadbackPassed -ne $true -or
        $data.generatedSourceExecuted -ne $false -or $data.executionEnabled -ne $false -or
        $data.runtimeQualified -ne $false -or $data.productAccepted -ne $false) { throw 'Incomplete repair evidence' }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_retained_two_file_repair_and_recheck_without_execution\s+\(' -Quiet)) {
        throw 'Missing explicit review test pass'
    }
    Guard
    Write-Host '=== EXACT TWO-FILE REPAIR RESULT (SOURCE ONLY) ==='
    $data | Select-Object commit,projectId,parentRunId,childRunId,repairCycleId,recheckId,authorizationBindingSha256,repairJobState,recheckJobState,sourceBuildPreflightPassed,independentRecheckPassed,historicalSourceReadbackPassed,generatedSourceExecuted,executionEnabled,runtimeQualified |
        ConvertTo-Json -Depth 25 | Write-Host
    Write-Host 'V8_RETAINED_TWO_FILE_REPAIR_PASS' -ForegroundColor Green
    Write-Host "Private repair report: $report"
} catch {
    Write-Host 'V8_RETAINED_TWO_FILE_REPAIR_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,stage,failureType,failureCode,triageRevision,repairAuthorized,repairAdmitted,repairCycleId,childRunId,repairJobState,repairJobError,sourcePreflight,recheckId,recheckJobState,recheckJobError,failureSourceFrames,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
}
