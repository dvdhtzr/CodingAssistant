# Model-free exact retained two-file triage preview. No repair or execution authorization.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit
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
$out = Join-Path $base ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'repair-proposal.json'
$values = @{
    CA_V8_RETAINED_REPAIR_REVIEW = '1'
    CA_V8_RETAINED_REPAIR_TRIAGE_PREVIEW = '1'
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
        'Actual_retained_generation_three_prepares_exact_repair_proposal','--output','Detailed','--no-progress','--no-ansi')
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
    if ($data.commit -cne $ExpectedCommit -or $data.version -cne 'actual-calculation-journal-retained-repair-v1' -or
        $data.projectId -cne '64073600ac923156eba457128a6d34ff' -or $data.parentRunId -cne 'b173d806c2b32ffe2694a87738452bfd' -or
        $data.passed -ne $true -or $data.stage -cne 'AwaitingExactTwoFileAuthorization' -or
        $data.retainedEvidenceReadbackPassed -ne $true -or $data.ownerTriageRequired -ne $true -or
        $data.exactRepairAuthorizationRequired -ne $true -or $data.repairAdmitted -ne $false -or $data.repairAuthorized -ne $false -or
        $data.generatedSourceExecuted -ne $false -or $data.executionEnabled -ne $false -or $data.runtimeQualified -ne $false -or
        $data.productAccepted -ne $false -or @($data.proposedPaths).Count -ne 2 -or ($data.proposedPaths -join ';') -cne 'app.js;index.html' -or
        $data.reviewInferenceRequested -ne $false -or $data.triagePreview.bindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $data.triagePreview.confirmation -cne ('AUTHORIZE RETAINED TWO-FILE REPAIR ' + $data.triagePreview.bindingSha256) -or
        $data.proposal.current -ne $true -or $data.proposal.sourceWriteAuthorized -ne $false -or
        @($data.proposal.decisions).Count -ne 0 -or @($data.matchingStaticFindingReferences).Count -lt 1) { throw 'Incomplete review evidence' }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_retained_generation_three_prepares_exact_repair_proposal\s+\(' -Quiet)) {
        throw 'Missing explicit review test pass'
    }
    Guard
    Write-Host '=== EXACT TWO-FILE TRIAGE PREVIEW (NO WRITE AUTHORITY) ==='
    $data | Select-Object commit,projectId,parentRunId,parentSourceSha256,parentLineageSha256,triagePreview |
        ConvertTo-Json -Depth 25 | Write-Host
    Write-Host 'V8_RETAINED_TWO_FILE_TRIAGE_PASS' -ForegroundColor Green
    Write-Host "Private triage report: $report"
} catch {
    Write-Host 'V8_RETAINED_TWO_FILE_TRIAGE_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,stage,failureType,failureCode,reviewJobState,reviewJobError,failureSourceFrames,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
}
