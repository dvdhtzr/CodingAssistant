# D12.4E2 read-only reviewer inventory and budget screening. No inference, pull or load.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$BenchmarkValidation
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
$benchmarkCommit = 'e70e08a8540f2fe70c4ef414993b21b8797a16f6'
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
Git @('merge-base','--is-ancestor',$benchmarkCommit,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/src/CodingAssistant.CodeAtlas/CausalReviewerBudget.cs',
    'v2/tests/CodingAssistant.CodeAtlas.Tests/StructuredCausalReasoningTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalBenchmarkTests.cs',
    'v2/Test-V8D12ReviewerFeasibility.ps1',
    'v2/docs/V8_D12_4_STRUCTURED_CAUSAL_REASONING_ADR.md'
)
$changed = @(Git @('diff','--name-only',$benchmarkCommit,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count) { throw 'Unexpected D12.4E2 delta' }
if (Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' }) {
    throw 'Clear existing qualification and Node overrides'
}
if (!$BenchmarkValidation) {
    $location = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12StructuredCausalReasoning'
    $matches = @(Get-ChildItem -LiteralPath $location -Recurse -File -Filter 'd12-4-reviewer-benchmark-validation.json' |
        Where-Object {
            $candidate = ReadJson $_.FullName
            $candidate.commit -ceq $benchmarkCommit -and $candidate.marker -ceq 'V8_D12_REVIEWER_BENCHMARK_PASS' -and
            $candidate.status -ceq 'Passed'
        })
    if ($matches.Count -lt 1) { throw 'No accepted benchmark validation found.' }
    $bindings = @($matches | ForEach-Object {
        $candidate = ReadJson $_.FullName
        "$($candidate.adaptiveValidationSha256)|$($candidate.benchmarkManifestSha256)|$($candidate.retainedReadbackSha256)|$($candidate.reviewPacketSha256)"
    } | Sort-Object -Unique)
    if ($bindings.Count -ne 1) { throw 'Conflicting accepted benchmark bindings. Supply -BenchmarkValidation explicitly.' }
    $BenchmarkValidation = ($matches | Sort-Object LastWriteTimeUtc,FullName -Descending | Select-Object -First 1).FullName
}
$BenchmarkValidation = (Resolve-Path -LiteralPath $BenchmarkValidation).Path
$benchmarkPrior = ReadJson $BenchmarkValidation
if ($benchmarkPrior.commit -cne $benchmarkCommit -or $benchmarkPrior.status -cne 'Passed' -or
    $benchmarkPrior.marker -cne 'V8_D12_REVIEWER_BENCHMARK_PASS' -or
    $benchmarkPrior.branch -cne $branch -or $benchmarkPrior.historicalAuthorizationConsumed -ne $true -or
    @($benchmarkPrior.stages | Where-Object { $_.exitCode -ne 0 }).Count -ne 0 -or
    (($benchmarkPrior.stages.name -join ',') -cne 'format,build,codeatlas,adaptive-receipts,prior-receipts,frozen-readback,benchmark')) { throw 'Invalid accepted benchmark validation' }
$manifest = (Resolve-Path -LiteralPath $benchmarkPrior.benchmarkManifest).Path
if ((Hash $manifest) -cne $benchmarkPrior.benchmarkManifestSha256) { throw 'Benchmark manifest changed' }
$benchmark = ReadJson $manifest
if ($benchmark.stage -cne 'PreparedForIndependentLabelReview' -or
    $benchmark.caseCount -ne $benchmarkPrior.caseCount -or $benchmark.labelledClaims -ne $benchmarkPrior.labelledClaims -or
    $benchmark.retainedReadbackSha256 -cne $benchmarkPrior.retainedReadbackSha256 -or
    $benchmark.reviewPacketSha256 -cne $benchmarkPrior.reviewPacketSha256) { throw 'Benchmark manifest binding mismatch' }
foreach ($flag in @('labelsOwnerApproved','modelTokenBudgetQualified','actualInferenceAuthorized','newActualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','semanticSufficiencyEstablished')) {
    if ($benchmark.$flag -ne $false) { throw "Unexpected benchmark manifest flag: $flag" }
}
$AdaptiveValidation = $benchmarkPrior.adaptiveValidation
if ((Hash $AdaptiveValidation) -cne $benchmarkPrior.adaptiveValidationSha256) { throw 'Accepted adaptive hash changed' }
$AdaptiveValidation = (Resolve-Path -LiteralPath $AdaptiveValidation).Path
$adaptive = ReadJson $AdaptiveValidation
if ($adaptive.commit -cne $adaptiveCommit -or $adaptive.status -cne 'Passed' -or
    $adaptive.marker -cne 'V8_D12_DURABLE_ADAPTIVE_INVESTIGATION_PASS' -or
    $adaptive.branch -cne $branch -or $adaptive.historicalAuthorizationConsumed -ne $true -or
    @($adaptive.stages | Where-Object { $_.exitCode -ne 0 }).Count -ne 0 -or
    (($adaptive.stages.name -join ',') -cne 'format,build,codeatlas,adaptive-receipts,prior-receipts,frozen-readback')) { throw 'Invalid accepted adaptive validation' }
if ($benchmarkPrior.adjudicationValidationSha256 -cne $adaptive.adjudicationValidationSha256 -or
    $benchmarkPrior.reviewValidationSha256 -cne $adaptive.reviewValidationSha256 -or
    $benchmarkPrior.foundationValidationSha256 -cne $adaptive.foundationValidationSha256 -or
    $benchmarkPrior.retainedReadbackSha256 -cne $adaptive.retainedReadbackSha256 -or
    $benchmarkPrior.reviewPacketSha256 -cne $adaptive.reviewPacketSha256) { throw 'Benchmark predecessor binding mismatch' }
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
    if ($prior.$flag -ne $false -or $accepted.$flag -ne $false -or $adjudication.$flag -ne $false -or $adaptive.$flag -ne $false -or $benchmarkPrior.$flag -ne $false) { throw "Unexpected historical flag: $flag" }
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
foreach ($file in @($BenchmarkValidation,$manifest,$AdaptiveValidation,$AdjudicationValidation,$ReviewValidation,$FoundationValidation,$ReadbackValidation,$read.reviewPacket,$read.actualValidation,$actual.privateReport,$report.isolatedDatabase)) {
    $pinned[$file] = Hash $file
}
foreach ($file in Get-ChildItem -LiteralPath $read.fixedDirectory -File -Recurse) { $pinned[$file.FullName] = Hash $file.FullName }
if (!$pinned.ContainsKey((Join-Path $read.fixedDirectory 'cohort.claim')) -or
    !$pinned.ContainsKey((Join-Path $read.fixedDirectory 'cohort.terminal.json'))) { throw 'Missing historical ledger' }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12StructuredCausalReasoning') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$state = [ordered]@{
    commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null
    benchmarkValidation=$BenchmarkValidation; benchmarkValidationSha256=$pinned[$BenchmarkValidation]
    benchmarkManifest=$manifest; benchmarkManifestSha256=$pinned[$manifest]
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
    $state | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $out 'd12-4-reviewer-feasibility-validation.json') -Encoding UTF8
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
    Write-Host '>> Read-only local Ollama metadata inventory'
    $uri = 'http://127.0.0.1:11434'
    $version = (Invoke-RestMethod -Uri "$uri/api/version" -Method Get -TimeoutSec 15 -MaximumRedirection 0).version
    $tags = @((Invoke-RestMethod -Uri "$uri/api/tags" -Method Get -TimeoutSec 15 -MaximumRedirection 0).models | Where-Object { $null -ne $_ })
    if ([string]::IsNullOrWhiteSpace($version) -or $tags.Count -gt 64) { throw 'Invalid or oversized local inventory' }
    $historical = $report.entry.cohort
    if ([string]::IsNullOrWhiteSpace($historical.model) -or $historical.modelDigest -cnotmatch '^[a-f0-9]{64}$') {
        throw 'Missing historical reviewer pin'
    }
    $models = @()
    foreach ($tag in ($tags | Sort-Object name)) {
        $name = [string]$tag.name
        $digest = ([string]$tag.digest) -creplace '^sha256:', ''
        if ([string]::IsNullOrWhiteSpace($name) -or $digest -cnotmatch '^[a-f0-9]{64}$') { throw 'Invalid installed model entry' }
        $remote = $name -match '(?i)(:cloud$|-cloud(?::|$))' -or $tag.remote_host -or $tag.remote_model
        $advertised = $null
        $capabilities = @()
        $architecture = $null
        $metadataStatus = 'RemoteOrCloudExcluded'
        $eligible = $false
        if (!$remote) {
            try {
                $show = Invoke-RestMethod -Uri "$uri/api/show" -Method Post -ContentType 'application/json' -Body (@{model=$name; verbose=$false} | ConvertTo-Json -Compress) -TimeoutSec 30 -MaximumRedirection 0
                $capabilities = @($show.capabilities | Where-Object { $_ })
                $architecture = $show.model_info.'general.architecture'
                if ($architecture) {
                    $field = $show.model_info.PSObject.Properties["$architecture.context_length"]
                    if ($field -and [long]$field.Value -gt 0) { $advertised = [long]$field.Value }
                }
                $eligible = $capabilities -ccontains 'completion' -and !$show.remote_host -and !$show.remote_model
                $metadataStatus = if ($eligible) { 'LocalCompletionMetadata' } else { 'CompletionNotConfirmed' }
            } catch {
                $metadataStatus = 'MetadataUnavailable'
            }
        }
        $models += [PSCustomObject]@{
            name=$name; digest=$digest; sizeBytes=[long]$tag.size
            parameterSize=$tag.details.parameter_size; quantization=$tag.details.quantization_level
            architecture=$architecture; capabilities=$capabilities; advertisedContextTokens=$advertised
            eligibleForScreening=[bool]$eligible; metadataStatus=$metadataStatus
            historicalNameMatch=($name -ceq $historical.model)
            historicalDigestMatch=($digest -ceq $historical.modelDigest)
        }
    }
    if (@($models | Group-Object name | Where-Object Count -gt 1).Count) { throw 'Duplicate local model name' }
    $running = @((Invoke-RestMethod -Uri "$uri/api/ps" -Method Get -TimeoutSec 15 -MaximumRedirection 0).models |
        Where-Object { $null -ne $_ } | Select-Object name,digest,size,size_vram,context_length)
    $computer = Get-CimInstance Win32_OperatingSystem
    $gpu = @()
    if (Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue) {
        $gpu = @(& nvidia-smi.exe --query-gpu=name,memory.total,memory.free --format=csv,noheader,nounits)
        if ($LASTEXITCODE -ne 0) { $gpu = @() }
    }
    $inventoryPath = Join-Path $out 'reviewer-inventory.json'
    $inventory = [ordered]@{
        stage='ReadOnlyLocalInventory'; benchmarkManifestSha256=$pinned[$manifest]
        endpoint=$uri; serverVersion=$version; historicalModel=$historical.model; historicalModelDigest=$historical.modelDigest
        models=$models; runningModels=$running
        totalMemoryKiB=[long]$computer.TotalVisibleMemorySize; freeMemoryKiB=[long]$computer.FreePhysicalMemory
        nvidiaGpuNameTotalFreeMiB=$gpu; actualInferenceRequested=$false; modelLoadedByThisScript=$false
    }
    [IO.File]::WriteAllText($inventoryPath, ($inventory | ConvertTo-Json -Depth 12), (New-Object System.Text.UTF8Encoding($false)))
    $inventoryHash = Hash $inventoryPath
    $budgetDirectory = Join-Path $out 'budget-private'
    $env:CA_V8_D12_4_FROZEN_READBACK = $ReadbackValidation
    $env:CA_V8_D12_4_BENCHMARK_MANIFEST = $manifest
    $env:CA_V8_D12_4_REVIEWER_INVENTORY = $inventoryPath
    $env:CA_V8_D12_4_BUDGET_DIRECTORY = $budgetDirectory
    try {
        RunStage 'reviewer-budget' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_4_owner_reviewer_budget_screening','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in @('CA_V8_D12_4_FROZEN_READBACK','CA_V8_D12_4_BENCHMARK_MANIFEST','CA_V8_D12_4_REVIEWER_INVENTORY','CA_V8_D12_4_BUDGET_DIRECTORY')) {
            Remove-Item "Env:$name" -ErrorAction SilentlyContinue
        }
    }
    RequirePass 'reviewer-budget' 'D12_4_owner_reviewer_budget_screening'
    $budgetPath = Join-Path $budgetDirectory 'reviewer-budget.json'
    $budget = ReadJson $budgetPath
    if ($budget.stage -cne 'MetadataOnlyReviewerScreening' -or $budget.inventorySha256 -cne $inventoryHash -or
        $budget.benchmarkManifestSha256 -cne $pinned[$manifest] -or $budget.reviewPacketSha256 -cne $read.reviewPacketSha256 -or
        $budget.retainedReadbackSha256 -cne $pinned[$ReadbackValidation] -or (Hash $inventoryPath) -cne $inventoryHash) { throw 'Invalid reviewer budget binding' }
    foreach ($flag in @('modelTokenBudgetQualified','labelsOwnerApproved','actualInferenceAuthorized','newActualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','semanticSufficiencyEstablished')) {
        if ($budget.$flag -ne $false) { throw "Unexpected reviewer budget flag: $flag" }
    }
    $versionAfter = (Invoke-RestMethod -Uri "$uri/api/version" -Method Get -TimeoutSec 15 -MaximumRedirection 0).version
    $tagsAfter = @((Invoke-RestMethod -Uri "$uri/api/tags" -Method Get -TimeoutSec 15 -MaximumRedirection 0).models | Where-Object { $null -ne $_ })
    $beforePins = @($tags | ForEach-Object { "$($_.name)|$($_.digest)|$($_.size)" } | Sort-Object)
    $afterPins = @($tagsAfter | ForEach-Object { "$($_.name)|$($_.digest)|$($_.size)" } | Sort-Object)
    if ($versionAfter -cne $version -or ($beforePins -join ';') -cne ($afterPins -join ';')) { throw 'Local inventory changed during screening' }
    $state['reviewerInventory'] = $inventoryPath
    $state['reviewerInventorySha256'] = $inventoryHash
    $state['reviewerBudget'] = $budgetPath
    $state['reviewerBudgetSha256'] = Hash $budgetPath
    $state['historicalReviewerPresent'] = @($models | Where-Object { $_.historicalNameMatch -and $_.historicalDigestMatch }).Count -eq 1
    $state['screenedModelCount'] = @($budget.models | Where-Object { $null -ne $_ }).Count
    $state['caseCount'] = $benchmark.caseCount
    $state['labelledClaims'] = $benchmark.labelledClaims
    $state['labelsOwnerApproved'] = $false
    $state['modelTokenBudgetQualified'] = $false
    $state['actualInferenceAuthorized'] = $false
    foreach ($file in $pinned.Keys) {
        if ((Hash $file) -cne $pinned[$file]) { throw "Historical evidence changed: $file" }
    }
    $ledgerFiles = @(Get-ChildItem -LiteralPath $read.fixedDirectory -File -Recurse)
    foreach ($file in $ledgerFiles) {
        if (!$pinned.ContainsKey($file.FullName)) { throw 'Unexpected new historical ledger file' }
    }
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_D12_REVIEWER_FEASIBILITY_PASS'
    SaveState
    Write-Host "Benchmark cases: $($state.caseCount); labelled claims: $($state.labelledClaims)"
    Write-Host "Historical reviewer: $($historical.model) | $($historical.modelDigest)"
    Write-Host "Historical reviewer exact pin installed: $($state.historicalReviewerPresent)"
    Write-Host "Ollama server: $version"
    Write-Host "Inventory: $inventoryPath"
    Write-Host "Budget: $budgetPath"
    $models | Select-Object name,parameterSize,quantization,advertisedContextTokens,eligibleForScreening,historicalDigestMatch | Format-Table -AutoSize | Out-Host
    $budget.models | Select-Object name,largestPromptUtf8Bytes,largestEstimatedOutputTokens,largestPlanningContextTokens,allWithinAdvertisedEstimate | Format-Table -AutoSize | Out-Host
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state['error'] = $_.Exception.Message
    $state.marker = 'V8_D12_REVIEWER_FEASIBILITY_FAIL'
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
