# D12.4E1 model-free blind reviewer benchmark validation. Never calls the actual cohort launcher.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$AdaptiveValidation
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-d12-4-structured-causal-reasoning'
$baseline = '6f3e23b9a91d6052572dae090728cb06bd39205d'
$foundation = '72d8556a3b22ac120c74c9099e400459dbc7128c'
$reviewCommit = '7c1917a7b067739a7cefc92550b5ac971b2f9293'
$adjudicationCommit = '20ad00847a5cead31994f36500ce8878f41056b3'
$adaptiveCommit = 'e52ef070ecfbba38fbc6efa40d83977f3a5bf69a'
$entry = '8e582b159e72b8400321e691a214e30a8ab9e4602d5f611958d0e465032bce3a'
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
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function ReadJson([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
Git @('merge-base','--is-ancestor',$adaptiveCommit,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/src/CodingAssistant.CodeAtlas/CausalReviewerBenchmark.cs',
    'v2/src/CodingAssistant.CodeAtlas/CausalBenchmarkControls.cs',
    'v2/tests/CodingAssistant.CodeAtlas.Tests/StructuredCausalReasoningTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalBenchmarkTests.cs',
    'v2/Test-V8D12ReviewerBenchmark.ps1',
    'v2/docs/V8_D12_4_STRUCTURED_CAUSAL_REASONING_ADR.md'
)
$changed = @(Git @('diff','--name-only',$adaptiveCommit,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count) { throw 'Unexpected D12.4E1 delta' }
if (Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' }) {
    throw 'Clear existing qualification and Node overrides'
}
if (!$AdaptiveValidation) {
    $location = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12StructuredCausalReasoning'
    $matches = @(Get-ChildItem -LiteralPath $location -Recurse -File -Filter 'd12-4-durable-adaptive-validation.json' |
        Where-Object {
            $candidate = ReadJson $_.FullName
            $candidate.commit -ceq $adaptiveCommit -and $candidate.marker -ceq 'V8_D12_DURABLE_ADAPTIVE_INVESTIGATION_PASS' -and
            $candidate.status -ceq 'Passed'
        })
    if ($matches.Count -lt 1) { throw 'No accepted durable adaptive validation found.' }
    $bindings = @($matches | ForEach-Object {
        $candidate = ReadJson $_.FullName
        "$($candidate.adjudicationValidationSha256)|$($candidate.reviewValidationSha256)|$($candidate.foundationValidationSha256)|$($candidate.retainedReadbackSha256)|$($candidate.reviewPacketSha256)"
    } | Sort-Object -Unique)
    if ($bindings.Count -ne 1) { throw 'Conflicting accepted adaptive bindings. Supply -AdaptiveValidation explicitly.' }
    $AdaptiveValidation = ($matches | Sort-Object LastWriteTimeUtc,FullName -Descending | Select-Object -First 1).FullName
}
$AdaptiveValidation = (Resolve-Path -LiteralPath $AdaptiveValidation).Path
$adaptive = ReadJson $AdaptiveValidation
if ($adaptive.commit -cne $adaptiveCommit -or $adaptive.status -cne 'Passed' -or
    $adaptive.marker -cne 'V8_D12_DURABLE_ADAPTIVE_INVESTIGATION_PASS' -or
    $adaptive.branch -cne $branch -or $adaptive.historicalAuthorizationConsumed -ne $true -or
    @($adaptive.stages | Where-Object { $_.exitCode -ne 0 }).Count -ne 0 -or
    (($adaptive.stages.name -join ',') -cne 'format,build,codeatlas,adaptive-receipts,prior-receipts,frozen-readback')) { throw 'Invalid accepted adaptive validation' }
$AdjudicationValidation = $adaptive.adjudicationValidation
if ((Hash $AdjudicationValidation) -cne $adaptive.adjudicationValidationSha256) { throw 'Accepted adjudication hash changed' }
$AdjudicationValidation = (Resolve-Path -LiteralPath $AdjudicationValidation).Path
$adjudication = ReadJson $AdjudicationValidation
if ($adjudication.commit -cne $adjudicationCommit -or $adjudication.status -cne 'Passed' -or
    $adjudication.marker -cne 'V8_D12_INDEPENDENT_CAUSAL_ADJUDICATION_PASS' -or
    $adjudication.branch -cne $branch -or $adjudication.historicalAuthorizationConsumed -ne $true -or
    @($adjudication.stages | Where-Object { $_.exitCode -ne 0 }).Count -ne 0 -or
    (($adjudication.stages.name -join ',') -cne 'format,build,codeatlas,frozen-readback')) { throw 'Invalid accepted adjudication' }
if ($adaptive.reviewValidationSha256 -cne $adjudication.reviewValidationSha256 -or
    $adaptive.foundationValidationSha256 -cne $adjudication.foundationValidationSha256 -or
    $adaptive.retainedReadbackSha256 -cne $adjudication.retainedReadbackSha256 -or
    $adaptive.reviewPacketSha256 -cne $adjudication.reviewPacketSha256) { throw 'Adaptive evidence binding mismatch' }
$ReviewValidation = $adjudication.reviewValidation
if ((Hash $ReviewValidation) -cne $adjudication.reviewValidationSha256) { throw 'Accepted review hash changed' }
$ReviewValidation = (Resolve-Path -LiteralPath $ReviewValidation).Path
$accepted = ReadJson $ReviewValidation
if ($accepted.commit -cne $reviewCommit -or $accepted.status -cne 'Passed' -or
    $accepted.marker -cne 'V8_D12_STRUCTURED_CAUSAL_REVIEW_CONTRACT_PASS' -or
    $accepted.branch -cne $branch -or $accepted.historicalAuthorizationConsumed -ne $true -or
    @($accepted.stages | Where-Object { $_.exitCode -ne 0 }).Count -ne 0 -or
    (($accepted.stages.name -join ',') -cne 'format,build,codeatlas,frozen-readback')) { throw 'Invalid accepted structured review' }
$FoundationValidation = (Resolve-Path -LiteralPath $accepted.foundationValidation).Path
if ((Hash $FoundationValidation) -cne $accepted.foundationValidationSha256) { throw 'Accepted foundation hash changed' }
if ($accepted.foundationValidationSha256 -cne $adjudication.foundationValidationSha256 -or
    $accepted.retainedReadbackSha256 -cne $adjudication.retainedReadbackSha256 -or
    $accepted.reviewPacketSha256 -cne $adjudication.reviewPacketSha256) { throw 'Adjudication binding mismatch' }
$prior = ReadJson $FoundationValidation
if ($prior.commit -cne $foundation -or $prior.status -cne 'Passed' -or
    $prior.marker -cne 'V8_D12_STRUCTURED_CAUSAL_FOUNDATION_PASS' -or
    $prior.branch -cne $branch -or $prior.historicalAuthorizationConsumed -ne $true -or
    @($prior.stages | Where-Object { $_.exitCode -ne 0 }).Count -ne 0 -or
    (($prior.stages.name -join ',') -cne 'format,build,codeatlas,frozen-readback')) { throw 'Invalid foundation validation' }
foreach ($flag in @('newActualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','semanticSufficiencyEstablished','runtimeQualified','productAccepted')) {
    if ($prior.$flag -ne $false -or $accepted.$flag -ne $false -or $adjudication.$flag -ne $false -or $adaptive.$flag -ne $false) { throw "Unexpected historical flag: $flag" }
}
$ReadbackValidation = $accepted.retainedReadback
if ($accepted.retainedReadbackSha256 -cne $prior.retainedReadbackSha256 -or
    $accepted.reviewPacketSha256 -cne $prior.reviewPacketSha256) { throw 'Historical review binding mismatch' }
$ReadbackValidation = (Resolve-Path -LiteralPath $ReadbackValidation).Path
if ((Hash $ReadbackValidation) -cne $prior.retainedReadbackSha256) { throw 'Foundation readback binding changed' }
$read = ReadJson $ReadbackValidation
if ($read.reviewPacketSha256 -cne $prior.reviewPacketSha256) { throw 'Foundation packet binding changed' }
if ($read.commit -cne $baseline -or $read.marker -cne 'V8_D12_ACTUAL_CAUSAL_READBACK_PASS' -or
    $read.status -cne 'Passed' -or $read.entryBindingSha256 -cne $entry -or
    $read.historicalAuthorizationConsumed -ne $true -or (Hash $read.reviewPacket) -cne $read.reviewPacketSha256 -or
    (Hash $read.actualValidation) -cne $read.actualValidationSha256) { throw 'Invalid retained readback' }
$actual = ReadJson $read.actualValidation
if ((Hash $actual.privateReport) -cne $read.actualReportSha256) { throw 'Historical actual report changed' }
$report = ReadJson $actual.privateReport
if ((Hash $report.isolatedDatabase) -cne $read.actualDatabaseSha256) { throw 'Historical actual database changed' }
$pinned = @{}
foreach ($file in @($AdaptiveValidation,$AdjudicationValidation,$ReviewValidation,$FoundationValidation,$ReadbackValidation,$read.reviewPacket,$read.actualValidation,$actual.privateReport,$report.isolatedDatabase)) {
    $pinned[$file] = Hash $file
}
foreach ($file in Get-ChildItem -LiteralPath $read.fixedDirectory -File -Recurse) { $pinned[$file.FullName] = Hash $file.FullName }
if (!$pinned.ContainsKey((Join-Path $read.fixedDirectory 'cohort.claim')) -or
    !$pinned.ContainsKey((Join-Path $read.fixedDirectory 'cohort.terminal.json'))) { throw 'Missing historical ledger' }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12StructuredCausalReasoning') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$state = [ordered]@{
    commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null
    adaptiveValidation=$AdaptiveValidation; adaptiveValidationSha256=$pinned[$AdaptiveValidation]
    adjudicationValidation=$AdjudicationValidation; adjudicationValidationSha256=$pinned[$AdjudicationValidation]
    reviewValidation=$ReviewValidation; reviewValidationSha256=$pinned[$ReviewValidation]
    foundationValidation=$FoundationValidation; foundationValidationSha256=$pinned[$FoundationValidation]
    retainedReadback=$ReadbackValidation; retainedReadbackSha256=$pinned[$ReadbackValidation]
    reviewPacketSha256=$read.reviewPacketSha256; historicalAuthorizationConsumed=$true; stages=@()
    newActualInferenceRequested=$false; generatedSourceExecuted=$false; repairAuthorized=$false
    executionEnabled=$false; semanticSufficiencyEstablished=$false; runtimeQualified=$false; productAccepted=$false
}
function SaveState {
    $state | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $out 'd12-4-reviewer-benchmark-validation.json') -Encoding UTF8
}
function RunStage([string]$Name,[string[]]$Arguments) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; exitCode=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    SaveState
    $p = $null
    try {
        Write-Host ">> $Name"
        $p = Start-Process -FilePath 'dotnet.exe' -ArgumentList $Arguments -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "$Name still running" }
        $row.exitCode = $p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        SaveState
        foreach ($file in @($stdout,$stderr)) {
            if (Test-Path -LiteralPath $file) { Get-Content -LiteralPath $file -Tail 30 | Write-Host }
        }
    }
}
function RequirePass([string]$Stage,[string]$Test) {
    if (!(Select-String -LiteralPath (Join-Path $out ($Stage+'.stdout.txt')) -Pattern ('^\s*passed .*\.'+[regex]::Escape($Test)+'(?:\s*\(|\()') -Quiet)) {
        throw "Missing passing control: $Test"
    }
}
Write-Host "Repository: $root"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Branch: $branch | commit: $ExpectedCommit"
Write-Host "Readback: $ReadbackValidation"
Write-Host "Evidence directory: $out"
$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    RunStage 'codeatlas' @('test','--project','tests/CodingAssistant.CodeAtlas.Tests','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RequirePass 'codeatlas' 'D12_4_structured_causal_projection_distinguishes_guard_and_conditional_read'
    RequirePass 'codeatlas' 'D12_4_adaptive_planning_requires_semantic_findings_and_detects_stagnation'
    RequirePass 'codeatlas' 'D12_4_structured_review_requires_directed_explanations_and_counterevidence_scope'
    RequirePass 'codeatlas' 'D12_4_independent_adjudication_identifies_semantic_failures_beyond_structure'
    RequirePass 'codeatlas' 'D12_4_adaptive_exact_obligations_bound_progress_and_exhaustion'
    RequirePass 'codeatlas' 'D12_4_blind_benchmark_scores_predeclared_claims_and_rejects_false_agreement'
    RunStage 'adaptive-receipts' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_4_durable_adaptive_receipts_and_escalation','--output','Detailed','--no-progress','--no-ansi')
    RequirePass 'adaptive-receipts' 'D12_4_durable_adaptive_receipts_and_escalation'
    RunStage 'prior-receipts' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_causal_persistent_receipt_controls','--output','Detailed','--no-progress','--no-ansi')
    RequirePass 'prior-receipts' 'D12_3_causal_persistent_receipt_controls'
    $env:CA_V8_D12_4_FROZEN_READBACK = $ReadbackValidation
    try {
        RunStage 'frozen-readback' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_4_frozen_actual_causal_readback_and_structured_projection','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        Remove-Item Env:CA_V8_D12_4_FROZEN_READBACK -ErrorAction SilentlyContinue
    }
    RequirePass 'frozen-readback' 'D12_4_frozen_actual_causal_readback_and_structured_projection'
    $benchmarkDirectory = Join-Path $out 'benchmark-private'
    $env:CA_V8_D12_4_FROZEN_READBACK = $ReadbackValidation
    $env:CA_V8_D12_4_BENCHMARK_DIRECTORY = $benchmarkDirectory
    try {
        RunStage 'benchmark' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_4_frozen_blind_benchmark_manifest','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        Remove-Item Env:CA_V8_D12_4_FROZEN_READBACK -ErrorAction SilentlyContinue
        Remove-Item Env:CA_V8_D12_4_BENCHMARK_DIRECTORY -ErrorAction SilentlyContinue
    }
    RequirePass 'benchmark' 'D12_4_frozen_blind_benchmark_manifest'
    $manifest = Join-Path $benchmarkDirectory 'benchmark-manifest.json'
    $benchmark = ReadJson $manifest
    if ($benchmark.stage -cne 'PreparedForIndependentLabelReview' -or
        $benchmark.retainedReadbackSha256 -cne $pinned[$ReadbackValidation] -or
        $benchmark.reviewPacketSha256 -cne $read.reviewPacketSha256 -or
        $benchmark.caseCount -lt 2 -or $benchmark.labelledClaims -lt 1 -or
        @($benchmark.cases).Count -ne $benchmark.caseCount) { throw 'Invalid private benchmark manifest' }
    foreach ($flag in @('labelsOwnerApproved','modelTokenBudgetQualified','actualInferenceAuthorized','newActualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','semanticSufficiencyEstablished')) {
        if ($benchmark.$flag -ne $false) { throw "Unexpected benchmark flag: $flag" }
    }
    $state['benchmarkManifest'] = $manifest
    $state['benchmarkManifestSha256'] = Hash $manifest
    $state['caseCount'] = $benchmark.caseCount
    $state['labelledClaims'] = $benchmark.labelledClaims
    $state['labelsOwnerApproved'] = $false
    $state['modelTokenBudgetQualified'] = $false
    foreach ($file in $pinned.Keys) {
        if ((Hash $file) -cne $pinned[$file]) { throw "Historical evidence changed: $file" }
    }
    $ledgerFiles = @(Get-ChildItem -LiteralPath $read.fixedDirectory -File -Recurse)
    foreach ($file in $ledgerFiles) {
        if (!$pinned.ContainsKey($file.FullName)) { throw 'Unexpected new historical ledger file' }
    }
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_D12_REVIEWER_BENCHMARK_PASS'
    SaveState
    Write-Host "Benchmark cases: $($state.caseCount); labelled claims: $($state.labelledClaims)"
    Write-Host "Private benchmark manifest: $manifest"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state['error'] = $_.Exception.Message
    $state.marker = 'V8_D12_REVIEWER_BENCHMARK_FAIL'
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
