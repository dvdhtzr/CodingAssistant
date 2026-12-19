# Explicit owner mapping approvals and real QA on retained generated source.
# No native admission, executable confirmation or generated execution.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$PreparationReport,
    [string[]]$MappingConfirmations,
    [string[]]$DiscrepancyConfirmations = @()
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-actual-candidate-qualification'
$accepted = '31dca3efe64310d042d7903be1bba31d714e0237'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain','--untracked-files=all')) { throw 'Dirty worktree' }
}
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' })
if ($optIns.Count -gt 0 -or (Test-Path Env:CA_BEHAVIORAL_DRIVER_PINS_JSON)) { throw 'Unset existing qualification opt-ins' }
$journal = Join-Path $env:LOCALAPPDATA 'CodingAssistant\pilot-attempts'
if (!(Test-Path -LiteralPath $journal -PathType Container) -or
    (Test-Path -LiteralPath (Join-Path $journal 'active'))) { throw 'Journal unavailable or active; do not modify it' }
$original = (Get-Item -LiteralPath $PreparationReport).FullName
$evidenceRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ActualCandidatePreparation'
if (!$original.StartsWith($evidenceRoot+'\',[StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($original) -cne 'candidate-preparation.json') { throw 'Wrong preparation report' }
$header = Get-Content -LiteralPath $original -Raw | ConvertFrom-Json
$replacement = $header.PSObject.Properties['cohort'] -and $header.cohort -ceq 'actual-calculation-journal-replacement-v1'
if ($replacement) {
    $accepted = $ExpectedCommit
    if ($header.sourceBuildPreflightPassed -ne $true -or $header.originalEvidenceReadbackPassed -ne $true) { throw 'Replacement source preflight required' }
}
$hostDirectory = if ($replacement) {
    Join-Path $evidenceRoot '31dca3efe643-70a416d1c10a48f78a50f9931496b9fb\private-candidates\host'
} else {
    Join-Path (Join-Path (Split-Path -Parent $original) 'private-candidates') 'host'
}
$workspace = Join-Path (Split-Path -Parent $original) 'private-candidates'
if ($header.commit -cne $accepted -or $header.passed -ne $true -or $header.stage -cne 'Complete' -or
    $header.classification -cne 'OWNER_LOCAL_ACTUAL_SOURCE_PREPARATION_NO_EXECUTION' -or
    $header.restartReadbackPassed -ne $true -or $header.workspace -cne $workspace -or
    $header.generatedSourceExecuted -ne $false -or $header.actualConsentSupplied -ne $false -or
    @($header.candidates).Count -ne 2) { throw 'Incomplete original preparation evidence' }
if (!(Test-Path -LiteralPath $hostDirectory -PathType Container)) { throw 'Retained database missing' }
$expected = @()
foreach ($scenario in @('positive','negative-history-persistence')) {
    $matchesForScenario = @($header.candidates | Where-Object { $_.scenario -ceq $scenario })
    if ($matchesForScenario.Count -ne 1) { throw 'Missing or duplicate scenario' }
    $candidate = $matchesForScenario[0]
    if ($candidate.reviewFile -cne ($scenario+'.review.json')) { throw 'Unexpected review filename' }
    $file = Join-Path $workspace $candidate.reviewFile
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -cne $candidate.reviewFileSha256) {
        throw 'Original review file hash mismatch'
    }
    & node.exe (Join-Path $root 'tools/m4/v2_candidate_source_preflight.mjs') $file $candidate.reviewFileSha256 $candidate.sourceSha256
    if ($LASTEXITCODE -ne 0) { throw 'Candidate static build preflight failed; no coverage or execution authority' }
    $package = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if ($package.packageSha256 -cne $candidate.packageSha256 -or
        $package.mapping.approvalSha256 -cne $candidate.mappingApprovalSha256 -or
        $package.mapping.confirmation -cne ('APPROVE COVERAGE MAPPING '+$candidate.mappingApprovalSha256)) {
        throw 'Original mapping identity mismatch'
    }
    $expected += $package.mapping.confirmation
    Write-Host "Scenario: $scenario | Expected runtime outcome: $($candidate.expectedOutcome)"
    Write-Host "Review package (inert JSON, read as text): $file"
    Write-Host "Source: $($candidate.sourceSha256) | Archive: $($candidate.archiveSha256)"
    $package.mapping.preview.criteria | ForEach-Object {
        Write-Host "$($_.criterionId): $($_.criterionText)"
        $_.cases | ForEach-Object { Write-Host "  $($_.status)" }
    }
    Write-Host $package.mapping.confirmation
}
if (!$MappingConfirmations -or @($MappingConfirmations).Count -eq 0) {
    Write-Host 'Review both private JSON packages as text before approving. These are mapping approvals only, not authorization to run generated source.'
    $MappingConfirmations = @(
        (Read-Host 'Type the exact positive mapping confirmation'),
        (Read-Host 'Type the exact negative mapping confirmation')
    )
}
if (@($MappingConfirmations).Count -ne 2 -or
    @($MappingConfirmations | Select-Object -Unique).Count -ne 2 -or
    @($expected | Where-Object { $_ -cnotin $MappingConfirmations }).Count -ne 0) {
    throw 'Exact owner mapping confirmations required; nothing admitted'
}
foreach ($decision in $DiscrepancyConfirmations) {
    if ($decision -cnotmatch '^ACCEPT MATCHED EVIDENCE [a-f0-9]{64}$') { throw 'Invalid discrepancy confirmation' }
}
$report = Join-Path $workspace ('coverage-review-'+[Guid]::NewGuid().ToString('N')+'.json')
$values = @{
    CA_V8_ACTUAL_CANDIDATE_COVERAGE = '1'
    CA_V8_REPLACEMENT_COHORT = $(if ($replacement) { '1' } else { '0' })
    CA_V8_COMMIT = $ExpectedCommit
    CA_V8_REPO = $root
    CA_V8_PREPARATION_REPORT = $original
    CA_V8_REPORT = $report
    CA_V8_MAPPING_CONFIRMATIONS = (ConvertTo-Json -InputObject @($MappingConfirmations) -Compress)
    CA_V8_DISCREPANCY_CONFIRMATIONS = (ConvertTo-Json -InputObject @($DiscrepancyConfirmations) -Compress)
}
$previous = @{}
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Write-Host "Retained workspace: $workspace"
Push-Location $v2
try {
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    foreach ($key in $values.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$values[$key],'Process')
    }
    $stdout = $report+'.stdout.txt'
    $stderr = $report+'.stderr.txt'
    $testArgs = @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',
        'Actual_QA_reviews_retained_candidates_without_execution','--output','Detailed','--no-progress','--no-ansi')
    $p = Start-Process -FilePath dotnet.exe -ArgumentList $testArgs -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) {
            Write-Host "Coverage review elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s"
            if (Test-Path -LiteralPath $report) {
                try { Write-Host ("Stage: "+(Get-Content -LiteralPath $report -Raw | ConvertFrom-Json).stage) }
                catch { Write-Host 'Report update in progress' }
            }
        }
        $exit = $p.ExitCode
    } finally { $p.Dispose() }
    if ($exit -ne 0) {
        foreach ($file in @($stdout,$stderr)) { Get-Content -LiteralPath $file -TotalCount 30 | Write-Host }
        throw "Actual coverage review failed: exit $exit"
    }
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing coverage report' }
    $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($result.commit -cne $ExpectedCommit -or $result.preparationCommit -cne $accepted -or
        $result.classification -cne 'OWNER_LOCAL_ACTUAL_CANDIDATE_COVERAGE_NO_EXECUTION' -or
        $result.passed -ne $true -or $result.stage -cne 'Complete' -or @($result.candidates).Count -ne 2 -or
        $result.sourceRegenerated -ne $false -or $result.generatedSourceExecuted -ne $false -or
        $result.executionPlanPrepared -ne $false -or $result.actualConsentSupplied -ne $false -or
        $result.executionEnabled -ne $false -or $result.runtimeQualified -ne $false -or
        $result.productAccepted -ne $false) { throw 'Incomplete review evidence' }
    $pending = 0
    $native = 0
    foreach ($c in $result.candidates) {
        $old = @($header.candidates | Where-Object { $_.scenario -ceq $c.scenario })
        if ($old.Count -ne 1 -or $old[0].packageSha256 -cne $c.packageSha256 -or
            $old[0].projectId -cne $c.projectId -or $old[0].runId -cne $c.runId -or
            $c.review.current -ne $true -or $c.review.jobState -cne 'Succeeded' -or
            $c.review.mappingApprovalId -cne $old[0].mappingApprovalSha256 -or
            $c.review.modelDigest -cne $header.qaModelDigest -or @($c.review.criteria).Count -ne 7) {
            throw 'Candidate or QA identity mismatch'
        }
        Write-Host "$($c.scenario): actual QA review $($c.review.id)"
        foreach ($criterion in $c.review.criteria) {
            Write-Host "  $($criterion.originalReceipt.criterionId): $($criterion.originalReceipt.verdict)"
            if ($null -ne $criterion.discrepancy -and $null -eq $criterion.ownerDecision) {
                $pending++
                Write-Host "    Pending owner decision: $($criterion.discrepancy.confirmation)"
            }
        }
        if ($null -ne $c.nativeIdentity) {
            if ($c.nativeIdentity.archiveSha256 -cne $old[0].archiveSha256 -or
                $c.nativeIdentity.coverageAuthoritySha256 -cne $c.authority.authoritySha256 -or
                $c.nativeReviewConfirmation -cne ('REVIEW EVALUATION '+$c.nativeIdentity.reviewSha256)) {
                throw 'Native identity mismatch'
            }
            $native++
            Write-Host "  Native planning review: $($c.nativeReviewConfirmation)"
        }
    }
    if ($replacement -and ($result.cohort -cne 'actual-calculation-journal-replacement-v1' -or
        $result.originalEvidenceReadbackPassed -ne $true)) { throw 'Replacement historical evidence readback missing' }
    if ($result.pendingDiscrepancies -ne $pending -or $result.nativePreviewCount -ne $native) {
        throw 'Review counts mismatch'
    }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_QA_reviews_retained_candidates_without_execution\s+\(' -Quiet)) {
        throw 'Missing explicit actual QA test pass'
    }
    if (Test-Path -LiteralPath (Join-Path $journal 'active')) { throw 'Active journal appeared' }
    Guard
    if ($pending -gt 0) {
        Write-Host 'V8_ACTUAL_CANDIDATE_QA_REVIEW_PENDING' -ForegroundColor Yellow
    } elseif ($native -eq 2) {
        if ($replacement) { Write-Host 'V8_REPLACEMENT_CANDIDATE_COVERAGE_PASS' -ForegroundColor Green }
        else { Write-Host 'V8_ACTUAL_CANDIDATE_COVERAGE_PASS' -ForegroundColor Green }
    } else { throw 'Incomplete native planning previews' }
} catch {
    Write-Host 'V8_ACTUAL_CANDIDATE_COVERAGE_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,passed,stage,failureType,failureCode,lastJobState,lastJobError,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Private coverage report: $report"
}
