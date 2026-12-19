# D11 qualification readiness: both plans on a disposable snapshot, never a live admission.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string[]]$NativeReviewConfirmations,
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
$baseline = '68fe1345596bc7590d248b20aae4112661307960'
$commissionCommit = '787022db76e2bd43a6f33db9042f6db9deef7950'
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/docs/COORDINATED_ROADMAP.md',
    'v2/Test-V8D11NativeReadiness.ps1',
    'v2/tests/CodingAssistant.Host.Tests/D11NativeReadinessTests.cs'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -ne 0 -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count -ne 0) { throw 'D11 native readiness delta is not exact' }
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
if ($integrationData.commit -cne $baseline -or $integrationData.status -cne 'Passed' -or
    $integrationData.marker -cne 'V8_D11_COVERAGE_INTEGRATION_PASS' -or
    $integrationData.reportSha256 -cne (Hash $integrationData.privateReview)) { throw 'Accepted integration evidence mismatch' }
$inputs += @($integration,$integrationData.privateReview)
$inputHashes = @{}
foreach ($file in $inputs) { $inputHashes[$file] = Hash $file }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D11NativeReadiness') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$report = Join-Path (Join-Path $out 'private-review') 'd11-native-readiness.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); mode='ModelFreeNativeReadiness'; actualInferenceRequested=$false; generatedSourceExecuted=$false; schemaChange=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'd11-native-readiness-validation.json') -Encoding UTF8 }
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
Write-Host "Evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    RunStage 'native-review-authority-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_native_review_authority_rejects_incomplete_duplicate_and_foreign_confirmations','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'native-review-authority-controls.stdout.txt') -Pattern '^\s*passed .*\.D11_native_review_authority_rejects_incomplete_duplicate_and_foreign_confirmations(?:\s*\(|\()' -Quiet)) { throw 'Missing exact review control pass' }
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $values = @{
        CA_V8_D11_NATIVE_READINESS = '1'
        CA_V8_D11_RETAINED_COMMISSION_VALIDATION = $commission
        CA_V8_D11_RETAINED_PREVIEW_VALIDATION = $preview
        CA_V8_D11_PREPARATION_EVIDENCE = $D11PreparationEvidence
        CA_V8_D11_QA_VALIDATION = $qa
        CA_V8_D11_INTEGRATION_VALIDATION = $integration
        CA_V8_D11_NATIVE_CONFIRMATIONS = (ConvertTo-Json -InputObject @($NativeReviewConfirmations) -Compress)
        CA_V8_REPO = $root
        CA_V8_COMMIT = $ExpectedCommit
        CA_V8_D11_NATIVE_REPORT = $report
    }
    $stage = 'owner-local-disposable-native-readiness'
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage $stage @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D11_retained_native_qualification_plan_readiness_without_execution','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out ($stage+'.stdout.txt')) -Pattern '^\s*passed .*\.D11_retained_native_qualification_plan_readiness_without_execution(?:\s*\(|\()' -Quiet)) { throw 'Missing explicit readiness pass' }
    $data = Read-Json $report
    if ($data.commit -cne $ExpectedCommit -or $data.passed -ne $true -or
        $data.commissionSha256 -cne $binding -or $data.integrationBindingSha256 -cne $integrationData.bindingSha256 -or
        $data.stage -cne 'AwaitingSeparateLiveOwnerSession' -or $data.disposablePlanCount -ne 2 -or
        $data.retainedIdentitiesAvailable -ne $true -or $data.readinessOnly -ne $true -or @($data.candidates).Count -ne 2) { throw 'Incomplete readiness report' }
    foreach ($flag in @('actualInferenceRequested','sourceRegenerated','generatedSourceExecuted','executionEnabled','executionPlanPrepared','actualConsentSupplied','runtimeQualified','productAccepted')) {
        if ($data.$flag -ne $false) { throw "Unsafe or incomplete flag: $flag" }
    }
    foreach ($candidate in $data.candidates) {
        if ($candidate.nativeReviewConfirmation -cnotin $required -or $candidate.disposablePlanReconstructed -ne $true -or
            $candidate.ownerPipeProbePassed -ne $true -or $candidate.transportProbePassed -ne $true -or
            $candidate.wrongConfirmationRefused -ne $true -or $candidate.retainedIdentityAvailable -ne $true -or
            $candidate.actualConsentSupplied -ne $false) { throw 'Candidate readiness incomplete' }
    }
    foreach ($file in $inputs) { if ((Hash $file) -cne $inputHashes[$file]) { throw 'Historical evidence changed' } }
    Guard
    $state['bindingSha256'] = $data.bindingSha256
    $state['privateReview'] = $report
    $state['reportSha256'] = Hash $report
    $state.status = 'Passed'
    $state.marker = 'V8_D11_NATIVE_READINESS_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Private report: $report"
    $data.candidates | Select-Object scenario,expectedOutcome,nativeReviewConfirmation,disposablePlanSha256,retainedIdentityAvailable | Format-List
    Write-Host 'Disposable digests are NOT execution authorizations. A fresh exact live owner session is required.'
} catch {
    $state.status = 'Failed'
    $state.marker = 'V8_D11_NATIVE_READINESS_FAIL'
    $state.error = $_.Exception.Message
    if (Test-Path -LiteralPath $report) {
        Read-Json $report | Select-Object commit,stage,passed,disposablePlanCount,retainedIdentitiesAvailable | Format-List
    }
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
