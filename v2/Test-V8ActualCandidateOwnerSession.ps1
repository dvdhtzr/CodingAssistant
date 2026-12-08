# Non-consuming readiness by default. Live mode requires two separate exact owner inputs.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$PreparationReport,
    [Parameter(Mandatory=$true)][string]$CoverageReport,
    [ValidateSet('readiness','recovery-readiness','positive','positive-successor','negative-history-persistence','post-recovery-readiness','post-recovery-positive')][string]$Scenario = 'readiness',
    [string]$ReadinessReport,
    [string]$CancellationReport,
    [string]$FailedReport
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
$workspace = Join-Path (Split-Path -Parent $original) 'private-candidates'
if ($header.commit -cne $accepted -or $header.passed -ne $true -or $header.stage -cne 'Complete' -or
    $header.classification -cne 'OWNER_LOCAL_ACTUAL_SOURCE_PREPARATION_NO_EXECUTION' -or
    $header.restartReadbackPassed -ne $true -or $header.workspace -cne $workspace -or
    $header.generatedSourceExecuted -ne $false -or $header.actualConsentSupplied -ne $false -or
    @($header.candidates).Count -ne 2) { throw 'Incomplete original preparation evidence' }
if (!(Test-Path -LiteralPath (Join-Path $workspace 'host') -PathType Container)) { throw 'Retained database missing' }
$coverageFile = (Get-Item -LiteralPath $CoverageReport).FullName
if ((Split-Path -Parent $coverageFile) -cne $workspace) { throw 'Coverage report must belong to the original retained workspace' }
$coverage = Get-Content -LiteralPath $coverageFile -Raw | ConvertFrom-Json
if ($coverage.commit -cne 'd91fefe09171355edf3527adf61e7d5d410cbc0a' -or
    $coverage.preparationCommit -cne $accepted -or $coverage.passed -ne $true -or
    $coverage.stage -cne 'Complete' -or $coverage.pendingDiscrepancies -ne 0 -or
    $coverage.nativePreviewCount -ne 2 -or $coverage.generatedSourceExecuted -ne $false -or
    $coverage.actualConsentSupplied -ne $false) { throw 'Exact successful coverage report required' }
$reviewConfirmation = ''
$successorConfirmation = ''
$readyFile = ''
$cancelledFile = ''
$recovery = $Scenario -cin @('recovery-readiness','positive-successor')
$postRecovery = $Scenario -cin @('post-recovery-readiness','post-recovery-positive')
$readinessOnly = $Scenario -cin @('readiness','recovery-readiness','post-recovery-readiness')
$candidateScenario = if ($recovery -or $postRecovery) { 'positive' } else { $Scenario }
$postRecoveryConfirmation = ''
$failedFile = ''
if ($postRecovery) {
    if (!$FailedReport) { throw 'Original authorized failure report required' }
    $failedFile = (Get-Item -LiteralPath $FailedReport).FullName
    if ((Split-Path -Parent $failedFile) -cne $workspace) { throw 'Wrong failed report workspace' }
    $failed = Get-Content -LiteralPath $failedFile -Raw | ConvertFrom-Json
    if ($failed.commit -cne '03916a05bae91b8486f02b3c4fa121abb730f298' -or
        $failed.scenario -cne 'positive-successor' -or $failed.stage -cne 'AuthorizedQualificationAttempt' -or
        $failed.failureCode -cne 'PILOT_TRANSPORT_RESPONSE_INVALID' -or $failed.actualConsentSupplied -ne $true -or
        $null -ne $failed.generatedSourceExecuted -or $failed.executionPlan.preflight.attemptId -cne 'fc81eb7c429586f9663fd0e8f63a5f94') {
        throw 'Exact failed authorized attempt required'
    }
}
if ($recovery) {
    if (!$CancellationReport) { throw 'Original cancelled owner session report required' }
    $cancelledFile = (Get-Item -LiteralPath $CancellationReport).FullName
    if ((Split-Path -Parent $cancelledFile) -cne $workspace) { throw 'Wrong cancellation workspace' }
    $cancelled = Get-Content -LiteralPath $cancelledFile -Raw | ConvertFrom-Json
    if ($cancelled.commit -cne '8836ef4807e0f933a17f1b1316ae064eaab9d148' -or
        $cancelled.stage -cne 'OwnerCancelled' -or $cancelled.scenario -cne 'positive' -or
        $cancelled.actualConsentSupplied -ne $false -or $cancelled.generatedSourceExecuted -ne $false -or
        $cancelled.executionPlanPrepared -ne $true) { throw 'Original cancellation report mismatch' }
}
if (!$readinessOnly) {
    if (!$ReadinessReport) { throw 'Live mode requires the successful same-commit readiness report' }
    $readyFile = (Get-Item -LiteralPath $ReadinessReport).FullName
    if ((Split-Path -Parent $readyFile) -cne $workspace) { throw 'Wrong readiness workspace' }
    $ready = Get-Content -LiteralPath $readyFile -Raw | ConvertFrom-Json
    if ($ready.commit -cne $ExpectedCommit -or $ready.passed -ne $true -or
        $ready.stage -cne 'Complete' -or $ready.readinessOnly -ne $true -or
        $ready.ownerPipeProbePassed -ne $true -or $ready.executionPlanPrepared -ne $false -or
        $ready.actualConsentSupplied -ne $false -or $ready.generatedSourceExecuted -ne $false) {
        throw 'Readiness evidence incomplete or stale'
    }
    $selected = @($coverage.candidates | Where-Object { $_.scenario -ceq $candidateScenario })
    if ($selected.Count -ne 1) { throw 'Exact scenario required' }
    Write-Host "Candidate: $Scenario | Archive: $($selected[0].nativeIdentity.archiveSha256)"
    Write-Host 'The live session will reserve one exact attempt. Cancellation, timeout or restart retires it; do not restart or rerun to obtain new consent.'
    Write-Host 'This is native planning approval only. Actual execution requires a separate exact plan confirmation later.'
    $expectedReview = $selected[0].nativeReviewConfirmation
    if ($recovery) {
        if ($ready.scenario -cne 'recovery-readiness' -or $ready.wrongSuccessorConfirmationRefused -ne $true -or
            $ready.disposableSuccessorLifecyclePassed -ne $true -or
            $ready.successorPlan.executionEnabled -ne $false -or
            $ready.successorPlan.binding.predecessorAttemptId -cne $cancelled.executionPlan.preflight.attemptId) {
            throw 'Exact successor readiness evidence required'
        }
        Write-Host 'Successor eligibility plan (no execution authority):'
        $ready.successorPlan | ConvertTo-Json -Depth 20 | Write-Host
        $expectedSuccessor = $ready.successorPlan.confirmation
        Write-Host $expectedSuccessor -ForegroundColor Cyan
        $successorConfirmation = Read-Host 'Type the exact APPROVE QUALIFICATION SUCCESSOR phrase (or CANCEL)'
        if ($successorConfirmation -cne $expectedSuccessor) { throw 'Successor not approved; no attempt created' }
        $expectedReview = $ready.successorReviewConfirmation
    }
    if ($postRecovery) {
        if ($ready.scenario -cne 'post-recovery-readiness' -or $ready.disposableMissingJournalRecoveryPassed -ne $true -or
            $ready.missingJournalPlan.binding.authorization.attemptId -cne $failed.executionPlan.preflight.attemptId -or
            $ready.missingJournalPlan.binding.authorization.executionPlanSha256 -cne $failed.executionPlan.executionPlanSha256 -or
            $ready.missingJournalPlan.historicalExecutionKnown -ne $false -or $ready.missingJournalPlan.executionEnabled -ne $false -or
            $ready.currentLaunchBridgeSha256 -cne (Get-FileHash -LiteralPath (Join-Path $root 'tools/m4/v2_qualification_dispatch_bridge.mjs')).Hash.ToLowerInvariant() -or
            $ready.missingJournalObserverSha256 -cne (Get-FileHash -LiteralPath (Join-Path $root 'tools/m4/v2_missing_journal_observation_bridge.mjs')).Hash.ToLowerInvariant()) {
            throw 'Exact same-commit recovery qualification required'
        }
        Write-Host 'Recovery disposition and fresh native review (no execution authority):' -ForegroundColor Cyan
        $ready.missingJournalPlan | ConvertTo-Json -Depth 25 | Write-Host
        Write-Host 'Historical execution remains UNKNOWN. Approving retires the old attempt permanently and approves one new review of the same source.'
        Write-Host $ready.missingJournalPlan.confirmation -ForegroundColor Cyan
        $postRecoveryConfirmation = Read-Host 'Paste the exact combined recovery/review phrase (or CANCEL)'
        if ($postRecoveryConfirmation -cne $ready.missingJournalPlan.confirmation) { throw 'Recovery not approved; no disposition or review created' }
    } else {
        Write-Host $expectedReview -ForegroundColor Cyan
        $reviewConfirmation = Read-Host 'Type the exact native review confirmation (or CANCEL)'
        if ($reviewConfirmation -cne $expectedReview) { throw 'Native review not approved; no attempt created' }
    }
}
$report = Join-Path $workspace ('owner-session-'+[Guid]::NewGuid().ToString('N')+'.json')
$consentFile = $report+'.owner-consent'
$values = @{
    CA_V8_ACTUAL_CANDIDATE_OWNER_SESSION = '1'
    CA_V8_COMMIT = $ExpectedCommit
    CA_V8_REPO = $root
    CA_V8_PREPARATION_REPORT = $original
    CA_V8_COVERAGE_REPORT = $coverageFile
    CA_V8_REPORT = $report
    CA_V8_OWNER_SCENARIO = $Scenario
    CA_V8_NATIVE_REVIEW_CONFIRMATION = $reviewConfirmation
    CA_V8_OWNER_READINESS_REPORT = $readyFile
    CA_V8_CANCELLED_OWNER_REPORT = $cancelledFile
    CA_V8_SUCCESSOR_CONFIRMATION = $successorConfirmation
    CA_V8_FAILED_OWNER_REPORT = $failedFile
    CA_V8_POST_RECOVERY_CONFIRMATION = $postRecoveryConfirmation
}
$previous = @{}
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Write-Host "Owner session mode: $Scenario | Retained workspace: $workspace"
Push-Location $v2
try {
    if ($Scenario -ceq 'post-recovery-readiness') {
        & node.exe (Join-Path $root 'tests/m4/test_m4_v2_missing_journal_observation.mjs')
        if ($LASTEXITCODE -ne 0) { throw 'Missing-journal observer controls failed' }
        & node.exe (Join-Path $root 'tests/m4/test_m4_v2_qualification_bridge.mjs')
        if ($LASTEXITCODE -ne 0) { throw 'Qualification bridge controls failed' }
    }
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    if ($readinessOnly) {
        & dotnet.exe test --solution CodingAssistant.slnx --no-build --no-progress --no-ansi |
            Tee-Object -FilePath ($report+'.backend.txt')
        if ($LASTEXITCODE -ne 0) { throw 'Backend regression failed' }
        & dotnet.exe ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --no-build
        if ($LASTEXITCODE -ne 0) { throw 'EF consistency failed' }
    }
    foreach ($key in $values.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$values[$key],'Process')
    }
    $stdout = $report+'.stdout.txt'
    $stderr = $report+'.stderr.txt'
    $testArgs = @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',
        'Actual_candidate_owner_session_revalidates_and_prepares_exact_plan','--output','Detailed','--no-progress','--no-ansi')
    $p = Start-Process -FilePath dotnet.exe -ArgumentList $testArgs -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $prompted = $false
    try {
        $handle = $p.Handle
        while (!$p.WaitForExit(2000)) {
            if (!(Test-Path -LiteralPath $report)) { continue }
            $status = $null
            try { $status = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json } catch { continue }
            if ($null -eq $status) { continue }
            if (!$prompted -and $status.stage -ceq 'AwaitingExactOwnerAuthorization') {
                if ($readinessOnly) { throw 'Readiness must never stage a live plan' }
                $prompted = $true
                $plan = $status.executionPlan
                if ($plan.version -cne 'windows-static-web-generated-qualification-execution-v1' -or
                    $plan.preflight.identity.archiveSha256 -cne $selected[0].nativeIdentity.archiveSha256 -or
                    $plan.executionPlanSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                    $plan.productionExecutionEnabled -ne $false -or
                    $plan.confirmation -cne ('AUTHORIZE QUALIFICATION RUN '+$plan.version+' '+$plan.executionPlanSha256)) {
                    throw 'Unexpected plan; no consent sent'
                }
                Write-Host 'Exact live qualification plan (metadata only):' -ForegroundColor Cyan
                $plan | ConvertTo-Json -Depth 20 | Write-Host
                Write-Host "Private plan report: $report"
                Write-Host "Authorization deadline UTC: $($status.authorizationDeadlineUtc)"
                Write-Host 'Do not restart the host. Review the exact plan before deciding. Production execution remains disabled.'
                $expires = [DateTimeOffset]::Parse($status.authorizationDeadlineUtc.ToString())
                while (!$p.HasExited -and [DateTimeOffset]::UtcNow -lt $expires) {
                    Write-Host ''
                    Write-Host 'EXECUTION AUTHORIZATION - not Git commit or native review phrase:' -ForegroundColor Cyan
                    Write-Host $plan.confirmation -ForegroundColor Cyan
                    $typed = Read-Host 'Paste the complete phrase above, or type CANCEL to retire the attempt'
                    if ($p.HasExited -or [DateTimeOffset]::UtcNow -ge $expires) {
                        Write-Host 'Authorization window expired; nothing submitted.' -ForegroundColor Yellow
                        break
                    }
                    if ($typed -cne 'CANCEL' -and $typed -cne $plan.confirmation) {
                        Write-Host 'Phrase mismatch. Nothing submitted; retry within the original deadline, or explicitly CANCEL.' -ForegroundColor Yellow
                        continue
                    }
                    if (Test-Path -LiteralPath $consentFile) { throw 'Unexpected consent file; no authorization sent' }
                    [IO.File]::WriteAllText($consentFile+'.tmp',$typed,[Text.UTF8Encoding]::new($false))
                    [IO.File]::Move($consentFile+'.tmp',$consentFile)
                    break
                }
            }
            if ([Math]::Floor($timer.Elapsed.TotalSeconds) % 30 -lt 2) {
                Write-Host "Owner session elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s | Stage: $($status.stage)"
            }
        }
        $exit = $p.ExitCode
    } finally { $p.Dispose() }
    if ($exit -ne 0) {
        foreach ($file in @($stdout,$stderr)) { Get-Content -LiteralPath $file -TotalCount 35 | Write-Host }
        throw "Owner session failed: exit $exit"
    }
    if (!(Test-Path -LiteralPath $report)) { throw 'Missing owner session report' }
    $result = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($result.commit -cne $ExpectedCommit -or $result.preparationCommit -cne $accepted -or
        $result.coverageCommit -cne 'd91fefe09171355edf3527adf61e7d5d410cbc0a' -or
        $result.classification -cne 'OWNER_LOCAL_ACTUAL_CANDIDATE_QUALIFICATION_SESSION' -or
        $result.scenario -cne $Scenario -or $result.sourceRegenerated -ne $false -or
        $result.executionEnabled -ne $false -or $result.runtimeQualified -ne $false -or
        $result.productAccepted -ne $false) { throw 'Owner session identity or closed policy mismatch' }
    if ($result.stage -cin @('OwnerCancelled','AuthorizationTimedOut')) {
        Write-Host "Owner session retired without authorization: $($result.stage). Do not replay." -ForegroundColor Yellow
        return
    }
    if ($result.passed -ne $true -or $result.stage -cne 'Complete' -or
        $result.ownerPipeProbePassed -ne $true -or @($result.candidates).Count -ne 2) { throw 'Incomplete owner session evidence' }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_candidate_owner_session_revalidates_and_prepares_exact_plan\s+\(' -Quiet)) {
        throw 'Missing explicit test pass'
    }
    if (Test-Path -LiteralPath (Join-Path $journal 'active')) { throw 'Active journal appeared; do not rerun' }
    Guard
    if ($readinessOnly) {
        if ($result.readinessOnly -ne $true -or $result.actualConsentSupplied -ne $false -or
            $result.generatedSourceExecuted -ne $false -or $result.executionPlanPrepared -ne $false) {
            throw 'Readiness admitted execution'
        }
        if ($postRecovery) {
            if ($result.disposableMissingJournalRecoveryPassed -ne $true -or
                $result.missingJournalPlan.binding.authorization.attemptId -cne $failed.executionPlan.preflight.attemptId -or
                $result.missingJournalPlan.historicalExecutionKnown -ne $false -or
                $result.missingJournalPlan.executionEnabled -ne $false -or
                $result.missingJournalPlan.planSha256 -cnotmatch '^[a-f0-9]{64} -ne $true -or
                $result.disposableSuccessorLifecyclePassed -ne $true -or
                $result.successorPlan.executionEnabled -ne $false -or
                $result.successorPlan.binding.predecessorAttemptId -cne $cancelled.executionPlan.preflight.attemptId -or
                @($result.candidates | Where-Object { $_.scenario -ceq 'negative-history-persistence' -and $_.available -eq $true }).Count -ne 1) {
                throw 'Incomplete successor eligibility or negative candidate changed'
            }
            Write-Host 'Exact successor plan (review only; no admission created):' -ForegroundColor Cyan
            $result.successorPlan | ConvertTo-Json -Depth 20 | Write-Host
            Write-Host $result.successorReviewConfirmation
            Write-Host 'V8_ACTUAL_CANDIDATE_SUCCESSOR_READINESS_PASS' -ForegroundColor Green
        } else {
            if (@($result.candidates | Where-Object { $_.available -ne $true }).Count -ne 0) { throw 'Readiness consumed an identity' }
            Write-Host 'V8_ACTUAL_CANDIDATE_OWNER_READINESS_PASS' -ForegroundColor Green
        }
    } else {
        if (!$prompted -or $result.readinessOnly -ne $false -or $result.actualConsentSupplied -ne $true -or
            $result.generatedSourceExecuted -ne $true -or $result.executionPlanPrepared -ne $true -or
            $result.executionResult.expectedOutcomeObserved -ne $true -or
            $result.executionResult.cleanupReceiptSha256 -cnotmatch '^[a-f0-9]{64}$') {
            throw 'Missing actual qualification or independent cleanup evidence'
        }
        if ($postRecovery -and $result.missingJournalDispositionSha256 -cnotmatch '^[a-f0-9]{64}
    }
} catch {
    Write-Host 'V8_ACTUAL_CANDIDATE_OWNER_SESSION_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,passed,stage,failureType,failureCode,TransportExitCode,TransportStdoutBytes,TransportStderrBytes,TransportBlockedReason,actualConsentSupplied,generatedSourceExecuted,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Private owner session report: $report"
}
 -or
                @($result.candidates | Where-Object { $_.scenario -ceq 'negative-history-persistence' -and $_.available -eq $true }).Count -ne 1) {
                throw 'Incomplete missing-journal recovery qualification'
            }
            Write-Host 'V8_POST_AUTHORIZATION_RECOVERY_READINESS_PASS' -ForegroundColor Green
        } elseif ($recovery) {
            if ($result.wrongSuccessorConfirmationRefused -ne $true -or
                $result.disposableSuccessorLifecyclePassed -ne $true -or
                $result.successorPlan.executionEnabled -ne $false -or
                $result.successorPlan.binding.predecessorAttemptId -cne $cancelled.executionPlan.preflight.attemptId -or
                @($result.candidates | Where-Object { $_.scenario -ceq 'negative-history-persistence' -and $_.available -eq $true }).Count -ne 1) {
                throw 'Incomplete successor eligibility or negative candidate changed'
            }
            Write-Host 'Exact successor plan (review only; no admission created):' -ForegroundColor Cyan
            $result.successorPlan | ConvertTo-Json -Depth 20 | Write-Host
            Write-Host $result.successorReviewConfirmation
            Write-Host 'V8_ACTUAL_CANDIDATE_SUCCESSOR_READINESS_PASS' -ForegroundColor Green
        } else {
            if (@($result.candidates | Where-Object { $_.available -ne $true }).Count -ne 0) { throw 'Readiness consumed an identity' }
            Write-Host 'V8_ACTUAL_CANDIDATE_OWNER_READINESS_PASS' -ForegroundColor Green
        }
    } else {
        if (!$prompted -or $result.readinessOnly -ne $false -or $result.actualConsentSupplied -ne $true -or
            $result.generatedSourceExecuted -ne $true -or $result.executionPlanPrepared -ne $true -or
            $result.executionResult.expectedOutcomeObserved -ne $true -or
            $result.executionResult.cleanupReceiptSha256 -cnotmatch '^[a-f0-9]{64}$') {
            throw 'Missing actual qualification or independent cleanup evidence'
        }
        Write-Host 'V8_ACTUAL_CANDIDATE_RUNTIME_ATTEMPT_PASS' -ForegroundColor Green
    }
} catch {
    Write-Host 'V8_ACTUAL_CANDIDATE_OWNER_SESSION_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,passed,stage,failureType,failureCode,TransportExitCode,TransportStdoutBytes,TransportStderrBytes,TransportBlockedReason,actualConsentSupplied,generatedSourceExecuted,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Private owner session report: $report"
}
) {
            throw 'Missing durable recovery disposition evidence'
        }
        Write-Host 'V8_ACTUAL_CANDIDATE_RUNTIME_ATTEMPT_PASS' -ForegroundColor Green
    }
} catch {
    Write-Host 'V8_ACTUAL_CANDIDATE_OWNER_SESSION_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,passed,stage,failureType,failureCode,TransportExitCode,TransportStdoutBytes,TransportStderrBytes,TransportBlockedReason,actualConsentSupplied,generatedSourceExecuted,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Private owner session report: $report"
}
 -or
                @($result.candidates | Where-Object { $_.scenario -ceq 'negative-history-persistence' -and $_.available -eq $true }).Count -ne 1) {
                throw 'Incomplete missing-journal recovery qualification'
            }
            Write-Host 'V8_POST_AUTHORIZATION_RECOVERY_READINESS_PASS' -ForegroundColor Green
        } elseif ($recovery) {
            if ($result.wrongSuccessorConfirmationRefused -ne $true -or
                $result.disposableSuccessorLifecyclePassed -ne $true -or
                $result.successorPlan.executionEnabled -ne $false -or
                $result.successorPlan.binding.predecessorAttemptId -cne $cancelled.executionPlan.preflight.attemptId -or
                @($result.candidates | Where-Object { $_.scenario -ceq 'negative-history-persistence' -and $_.available -eq $true }).Count -ne 1) {
                throw 'Incomplete successor eligibility or negative candidate changed'
            }
            Write-Host 'Exact successor plan (review only; no admission created):' -ForegroundColor Cyan
            $result.successorPlan | ConvertTo-Json -Depth 20 | Write-Host
            Write-Host $result.successorReviewConfirmation
            Write-Host 'V8_ACTUAL_CANDIDATE_SUCCESSOR_READINESS_PASS' -ForegroundColor Green
        } else {
            if (@($result.candidates | Where-Object { $_.available -ne $true }).Count -ne 0) { throw 'Readiness consumed an identity' }
            Write-Host 'V8_ACTUAL_CANDIDATE_OWNER_READINESS_PASS' -ForegroundColor Green
        }
    } else {
        if (!$prompted -or $result.readinessOnly -ne $false -or $result.actualConsentSupplied -ne $true -or
            $result.generatedSourceExecuted -ne $true -or $result.executionPlanPrepared -ne $true -or
            $result.executionResult.expectedOutcomeObserved -ne $true -or
            $result.executionResult.cleanupReceiptSha256 -cnotmatch '^[a-f0-9]{64}$') {
            throw 'Missing actual qualification or independent cleanup evidence'
        }
        if ($postRecovery -and $result.missingJournalDispositionSha256 -cnotmatch '^[a-f0-9]{64}
    }
} catch {
    Write-Host 'V8_ACTUAL_CANDIDATE_OWNER_SESSION_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,passed,stage,failureType,failureCode,TransportExitCode,TransportStdoutBytes,TransportStderrBytes,TransportBlockedReason,actualConsentSupplied,generatedSourceExecuted,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Private owner session report: $report"
}
) {
            throw 'Missing durable recovery disposition evidence'
        }
        Write-Host 'V8_ACTUAL_CANDIDATE_RUNTIME_ATTEMPT_PASS' -ForegroundColor Green
    }
} catch {
    Write-Host 'V8_ACTUAL_CANDIDATE_OWNER_SESSION_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,passed,stage,failureType,failureCode,TransportExitCode,TransportStdoutBytes,TransportStderrBytes,TransportBlockedReason,actualConsentSupplied,generatedSourceExecuted,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Private owner session report: $report"
}
