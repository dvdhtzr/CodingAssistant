# Positive D11 only. Prepare never consumes a retained native review or executes source.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string[]]$NativeReviewConfirmations,
    [ValidateSet('Prepare','Live')][string]$Phase = 'Prepare',
    [string]$PreparationValidation,
    [string]$D11PreparationEvidence
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-actual-candidate-qualification'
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
$baseline = '07d6f59c338871b622f0db2e8036f8f45cc06d44'
$commissionCommit = '787022db76e2bd43a6f33db9042f6db9deef7950'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/Test-V8D11PositiveOwnerSession.ps1',
    'v2/tests/CodingAssistant.Host.Tests/D11PositiveOwnerSessionTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -ne 0 -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count -ne 0) { throw 'D11 positive owner delta is not exact' }
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' })
if ($optIns.Count -gt 0) { throw "Clear existing qualification overrides: $($optIns.Name -join ', ')" }
$required = @(
    'REVIEW EVALUATION f58c17d59211c3fb1e81fc34eba8795089550375523b0a4acf03f627b84f3e8a',
    'REVIEW EVALUATION de81e6d8a60fc7cdfd0787561cd31420835289b7e25f969042c2ae69a0daf2e9'
)
if ($NativeReviewConfirmations.Count -ne 2 -or @($required | Where-Object { $_ -cnotin $NativeReviewConfirmations }).Count -ne 0) {
    throw 'Both exact native review confirmations are required'
}
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function Read-Json([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
$prior = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveLiveAdapter'
$commission = Join-Path $prior '787022db76e2-147c3ca40bbf4929929f042f2e60c2ed\d11-live-validation.json'
$preview = Join-Path $prior '787022db76e2-96eba81cb1e34901ba4437584d2aa216\d11-live-validation.json'
$failed = Join-Path $prior '787022db76e2-7c73713d15eb45f0bf199093e9a31bd9\d11-live-validation.json'
$commissionData = Read-Json $commission
$previewData = Read-Json $preview
$binding = '2244a76e0b42180f93c05a5142b7843aff9379b21523749918d9433471878ec6'
if ($commissionData.status -cne 'Passed' -or $commissionData.marker -cne 'V8_D11_LIVE_SOURCE_ONLY_PASS' -or
    $commissionData.bindingSha256 -cne $binding -or $commissionData.commit -cne $commissionCommit -or
    $previewData.status -cne 'Passed' -or $previewData.marker -cne 'V8_D11_LIVE_ADAPTER_PASS' -or
    $previewData.bindingSha256 -cne $binding -or $previewData.commit -cne $commissionCommit) { throw 'Accepted commission or preview mismatch' }
if (!$D11PreparationEvidence) {
    $matches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectivePreparationValidation') -Filter 'd11-preparation-validation.json' -Recurse -File |
        Where-Object {
            $candidate = Read-Json $_.FullName
            $candidate.commit -ceq 'efb8445b331f9c93b58f21aeaa52b98dc466bf6d' -and $candidate.status -ceq 'Passed' -and $candidate.marker -ceq 'V8_D11_PREPARATION_FOUNDATION_PASS'
        })
    if ($matches.Count -ne 1) { throw 'Expected one accepted D11 foundation; supply -D11PreparationEvidence if ambiguous' }
    $D11PreparationEvidence = $matches[0].FullName
}
$D11PreparationEvidence = (Get-Item -LiteralPath $D11PreparationEvidence).FullName
$inputs = @($commission,$preview,$failed,$commissionData.privateReview,$previewData.privateReview,$D11PreparationEvidence)
$qa = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11RetainedCoverage\cbeeba1f65bb-68aa71ded3294dc0bdd5fe84757030dd\d11-retained-coverage-validation.json'
$qaData = Read-Json $qa
if ($qaData.commit -cne 'cbeeba1f65bbdc8f25037b0b364c5af22c88ce89' -or $qaData.status -cne 'Passed' -or
    $qaData.marker -cne 'V8_D11_INDEPENDENT_QA_PASS' -or
    $qaData.bindingSha256 -cne 'c3fb8674f35179aeca025ff101aa8512404f58716905c5a8dd8e0446bea227c6' -or
    $qaData.reportSha256 -cne (Hash $qaData.privateReview)) { throw 'Accepted QA evidence mismatch' }
$inputs += @($qa,$qaData.privateReview)
$integration = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11CoverageIntegration\68fe1345596b-4587e9c97d69488c9294e359bafe0c3b\d11-coverage-integration-validation.json'
$integrationData = Read-Json $integration
if ($integrationData.commit -cne '68fe1345596bc7590d248b20aae4112661307960' -or $integrationData.status -cne 'Passed' -or
    $integrationData.marker -cne 'V8_D11_COVERAGE_INTEGRATION_PASS' -or
    $integrationData.reportSha256 -cne (Hash $integrationData.privateReview)) { throw 'Accepted integration evidence mismatch' }
$inputs += @($integration,$integrationData.privateReview)
$readinessMatches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11NativeReadiness') -Filter 'd11-native-readiness-validation.json' -Recurse -File |
    Where-Object {
        $data = Read-Json $_.FullName
        $data.commit -ceq $baseline -and $data.status -ceq 'Passed' -and $data.marker -ceq 'V8_D11_NATIVE_READINESS_PASS'
    })
if ($readinessMatches.Count -ne 1) { throw 'Expected one accepted native readiness validation' }
$readiness = $readinessMatches[0].FullName
$ready = Read-Json $readiness
if ($ready.reportSha256 -cne (Hash $ready.privateReview)) { throw 'Readiness report hash mismatch' }
$inputs += @($readiness,$ready.privateReview)
$ledger = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CorrectiveCohort\6630da078ed609a1b899726fe4f553ca5f38720ed309cd7b2acd59e2eb098a10-host-native-positive'
if (Test-Path -LiteralPath $ledger) { throw 'Existing positive owner ledger requires durable readback; no replay' }
if ($Phase -ceq 'Prepare' -and $PreparationValidation) { throw 'Prepare does not accept live authority' }
if ($Phase -ceq 'Live') {
    if (!$PreparationValidation) { throw 'Accepted same-commit preparation validation required' }
    $PreparationValidation = (Get-Item -LiteralPath $PreparationValidation).FullName
    $prepared = Read-Json $PreparationValidation
    if ($prepared.commit -cne $ExpectedCommit -or $prepared.status -cne 'Passed' -or
        $prepared.marker -cne 'V8_D11_POSITIVE_OWNER_PREPARATION_PASS' -or $prepared.reportSha256 -cne (Hash $prepared.privateReview)) { throw 'Invalid preparation validation' }
    $inputs += @($PreparationValidation,$prepared.privateReview)
}
$inputHashes = @{}
foreach ($file in $inputs) { $inputHashes[$file] = Hash $file }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11PositiveOwnerSession') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd11-positive-owner.json'
$consentFile = $report+'.owner-consent'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); phase=$Phase; actualInferenceRequested=$false; generatedSourceExecuted=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd11-positive-owner-validation.json') -Encoding UTF8 }
function RunStage([string]$Name,[string[]]$Arguments,[string]$Executable = 'dotnet.exe',[string]$WorkingDirectory = $v2) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; executable=$Executable; workingDirectory=$WorkingDirectory; arguments=$Arguments; exitCode=$null; seconds=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    $timer = [Diagnostics.Stopwatch]::StartNew()
    Write-Host ">> $Name | $Executable $($Arguments -join ' ')"
    SaveState
    $p = $null
    try {
        $p = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory $WorkingDirectory -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "$Name elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s" }
        $row.exitCode = $p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        $row.seconds = [Math]::Round($timer.Elapsed.TotalSeconds,2)
        SaveState
        foreach ($file in @($stdout,$stderr)) {
            if (Test-Path -LiteralPath $file) {
                Get-Content -LiteralPath $file -Tail 25 | Write-Host
                if ($row.exitCode -ne 0) {
                    Select-String -LiteralPath $file -Pattern '^\s*failed ', 'Assert\.', 'error [A-Z]+[0-9]+:', 'error WHITESPACE:', 'Exception:' -Context 0,6 |
                        Select-Object -First 20 | ForEach-Object { Write-Host $_.ToString() }
                }
            }
        }
        Write-Host "$Name elapsed $($row.seconds)s | exit $($row.exitCode)"
    }
}
$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Phase: $Phase | evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    if ($Phase -ceq 'Prepare') {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
        RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    }
    $values = @{
        CA_V8_D11_POSITIVE_OWNER = '1'
        CA_V8_D11_POSITIVE_PHASE = $Phase
        CA_V8_D11_RETAINED_COMMISSION_VALIDATION = $commission
        CA_V8_D11_RETAINED_PREVIEW_VALIDATION = $preview
        CA_V8_D11_PREPARATION_EVIDENCE = $D11PreparationEvidence
        CA_V8_D11_QA_VALIDATION = $qa
        CA_V8_D11_INTEGRATION_VALIDATION = $integration
        CA_V8_D11_READINESS_VALIDATION = $readiness
        CA_V8_D11_NATIVE_CONFIRMATIONS = (ConvertTo-Json -InputObject @($NativeReviewConfirmations) -Compress)
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
        CA_V8_D11_POSITIVE_REPORT = $report
    }
    if ($Phase -ceq 'Live') { $values['CA_V8_D11_POSITIVE_PREPARED_VALIDATION'] = $PreparationValidation }
    $argsTest = @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_positive_owner_session_prepare_or_exact_human_execution','--output','Detailed','--no-progress','--no-ansi')
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        if ($Phase -ceq 'Prepare') {
            $stage = 'positive-owner-preparation'
            RunStage $stage $argsTest
        } else {
            $stage = 'exact-positive-owner-session'
            $stdout = Join-Path $out ($stage+'.stdout.txt')
            $stderr = Join-Path $out ($stage+'.stderr.txt')
            $row = [ordered]@{name=$stage; executable='dotnet.exe'; workingDirectory=$v2; arguments=$argsTest; exitCode=$null; seconds=$null; stdout=$stdout; stderr=$stderr}
            $state.stages += $row
            SaveState
            $p = Start-Process -FilePath dotnet.exe -ArgumentList $argsTest -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
            $timer = [Diagnostics.Stopwatch]::StartNew()
            $prompted = $false
            try {
                $handle = $p.Handle
                while (!$p.WaitForExit(2000)) {
                    if (!(Test-Path -LiteralPath $report)) { continue }
                    try { $status = Read-Json $report } catch { continue }
                    if (!$prompted -and $status.stage -ceq 'AwaitingExactOwnerAuthorization') {
                        $prompted = $true
                        $plan = $status.executionPlan
                        $expectedIdentity = (Read-Json $ready.privateReview).candidates | Where-Object scenario -CEQ 'positive'
                        if ($status.bindingSha256 -cne $prepared.bindingSha256 -or $status.commit -cne $ExpectedCommit -or
                            $status.scenario -cne 'positive' -or $plan.version -cne 'windows-static-web-generated-qualification-execution-v1' -or
                            $plan.preflight.identity.reviewSha256 -cne $expectedIdentity.nativeIdentity.reviewSha256 -or
                            $plan.preflight.identity.archiveSha256 -cne $expectedIdentity.nativeIdentity.archiveSha256 -or
                            $plan.preflight.identity.coverageAuthoritySha256 -cne $expectedIdentity.nativeIdentity.coverageAuthoritySha256 -or
                            $plan.productionExecutionEnabled -ne $false -or $plan.executionPlanSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                            $plan.confirmation -cne ('AUTHORIZE QUALIFICATION RUN '+$plan.version+' '+$plan.executionPlanSha256)) { throw 'Unexpected live plan; no consent sent' }
                        Write-Host 'Exact live positive qualification plan (metadata only):' -ForegroundColor Cyan
                        $plan | ConvertTo-Json -Depth 20 | Write-Host
                        Write-Host "Private plan report: $report"
                        Write-Host "Authorization deadline UTC: $($status.authorizationDeadlineUtc)"
                        Write-Host 'Do not restart. Separate exact human authorization is required. Production execution stays disabled.'
                        $expires = [DateTimeOffset]::Parse($status.authorizationDeadlineUtc.ToString())
                        while (!$p.HasExited -and [DateTimeOffset]::UtcNow -lt $expires) {
                            Write-Host $plan.confirmation -ForegroundColor Cyan
                            $typed = Read-Host 'Review the plan, then paste the complete authorization or type CANCEL'
                            if ($p.HasExited -or [DateTimeOffset]::UtcNow -ge $expires) { break }
                            if ($typed -cne 'CANCEL' -and $typed -cne $plan.confirmation) {
                                Write-Warning 'Phrase mismatch. Nothing submitted.'
                                continue
                            }
                            if (Test-Path -LiteralPath $consentFile) { throw 'Unexpected consent file' }
                            [IO.File]::WriteAllText($consentFile+'.tmp',$typed,[Text.UTF8Encoding]::new($false))
                            [IO.File]::Move($consentFile+'.tmp',$consentFile)
                            break
                        }
                    }
                    if ([Math]::Floor($timer.Elapsed.TotalSeconds) % 30 -lt 2) {
                        Write-Host "Owner session elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s | Stage: $($status.stage)"
                    }
                }
                $row.exitCode = $p.ExitCode
                if ($row.exitCode -ne 0) { throw "Owner session failed: exit $($row.exitCode)" }
            } finally {
                $row.seconds = [Math]::Round($timer.Elapsed.TotalSeconds,2)
                $p.Dispose()
                SaveState
                Get-Content -LiteralPath $stdout -TotalCount 30 | Write-Host
                Get-Content -LiteralPath $stderr -Tail 30 | Write-Host
            }
        }
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.phase -cne $Phase -or $data.scenario -cne 'positive' -or
        $data.commissionSha256 -cne $binding -or $data.readinessBindingSha256 -cne $ready.bindingSha256 -or
        $data.executionEnabled -ne $false -or $data.runtimeQualified -ne $false -or
        $data.productAccepted -ne $false -or $data.sourceRegenerated -ne $false -or $data.actualInferenceRequested -ne $false) { throw 'Unexpected owner session state' }
    if ($Phase -ceq 'Live' -and $data.stage -cin @('OwnerCancelled','AuthorizationTimedOut')) {
        $state.status = 'Retired'
        $state.marker = 'V8_D11_POSITIVE_OWNER_RETIRED'
        SaveState
        Write-Warning 'Attempt retired without authorization. Do not retry; read back durable claim.'
        return
    }
    if ($data.passed -ne $true -or $data.ownerPipeProbePassed -ne $true) { throw 'Incomplete positive owner report' }
    if (!(Select-String -LiteralPath (Join-Path $out ($stage+'.stdout.txt')) -Pattern '^\s*passed .*\.D11_positive_owner_session_prepare_or_exact_human_execution(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit owner session pass' }
    if ($Phase -ceq 'Prepare') {
        if ($data.stage -cne 'AwaitingExplicitLivePositiveOwnerSession' -or $data.retainedIdentitiesAvailable -ne $true -or
            $data.executionPlanPrepared -ne $false -or $data.actualConsentSupplied -ne $false -or
            $data.generatedSourceExecuted -ne $false -or (Test-Path -LiteralPath $ledger)) { throw 'Preparation consumed live authority' }
        $state.marker = 'V8_D11_POSITIVE_OWNER_PREPARATION_PASS'
    } else {
        if (!$prompted -or $data.stage -cne 'Complete' -or $data.bindingSha256 -cne $prepared.bindingSha256 -or
            $data.actualConsentSupplied -ne $true -or $data.generatedSourceExecuted -ne $true -or
            $data.executionResult.expectedOutcomeObserved -ne $true -or $data.executionResult.observation.passed -ne 7 -or
            $data.executionResult.cleanupReceiptSha256 -cnotmatch '^[a-f0-9]{64}$' -or $data.negativeIdentityAvailable -ne $true) { throw 'Incomplete actual qualification evidence' }
        $state.marker = 'V8_D11_POSITIVE_RUNTIME_ATTEMPT_PASS'
        $state.generatedSourceExecuted = $true
    }
    foreach ($file in $inputs) { if ((Hash $file) -cne $inputHashes[$file]) { throw 'Historical evidence changed' } }
    Guard
    $state['bindingSha256'] = $data.bindingSha256
    $state['privateReview'] = $report
    $state['reportSha256'] = Hash $report
    $state.status = 'Passed'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private report: $report"
    Write-Host "Validation: $(Join-Path $out 'd11-positive-owner-validation.json')"
} catch {
    $state.status = 'Failed'
    $state.marker = if ($Phase -ceq 'Prepare') { 'V8_D11_POSITIVE_OWNER_PREPARATION_FAIL' } else { 'V8_D11_POSITIVE_RUNTIME_ATTEMPT_FAIL' }
    $state.error = $_.Exception.Message
    if (Test-Path -LiteralPath $report) {
        $failure = Read-Json $report
        $state.generatedSourceExecuted = $failure.generatedSourceExecuted
        $failure | Select-Object commit,stage,passed,failureType,failureCode,actualConsentSupplied,generatedSourceExecuted | Format-List
    } elseif ($Phase -ceq 'Live') { $state.generatedSourceExecuted = $null }
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    if ($Phase -ceq 'Live') { Write-Warning 'Do not retry before durable owner ledger and cleanup readback.' }
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
