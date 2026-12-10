# D12.3 owner-local, model-free actual investigation entry preview (local inventory GET only).
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$AcceptedReadback,
    [string]$AcceptedPreparation,
    [string]$AcceptedDispatch,
    [string]$AcceptedCohortPreflight,
    [string]$AcceptedOrchestration
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-d12-3-causal-investigation'
$baseline = '472eb025f74a8a59ebd35f7c6dc4775615bbe356'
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
function Hash([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function ReadJson([string]$Path) { Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json }
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
Git @('merge-base','--is-ancestor',$baseline,$ExpectedCommit) | Out-Host
$allowed = @(
    'v2/Test-V8D12CausalInvestigation.ps1',
    'v2/docs/V8_D12_3_CAUSAL_INVESTIGATION_ADR.md',
    'v2/src/CodingAssistant.Application/Agents/AgentContracts.cs',
    'v2/src/CodingAssistant.Application/Agents/CausalSelectionContract.cs',
    'v2/src/CodingAssistant.Agents/AgentInvoker.cs',
    'v2/src/CodingAssistant.Agents/Ollama/OllamaChatClient.cs',
    'v2/src/CodingAssistant.Agents/Ollama/OllamaResponse.cs',
    'v2/tests/CodingAssistant.Agents.Tests/CausalSelectionWireTests.cs',
    'v2/src/CodingAssistant.CodeAtlas/CausalEvidenceCatalog.cs',
    'v2/src/CodingAssistant.CodeAtlas/CausalInvestigationPrompt.cs',
    'v2/src/CodingAssistant.CodeAtlas/CausalInvestigationProjection.cs',
    'v2/src/CodingAssistant.CodeAtlas/CausalInvestigationProtocol.cs',
    'v2/src/CodingAssistant.CodeAtlas/CodeAtlasEcmaIndexer.Causal.cs',
    'v2/src/CodingAssistant.CodeAtlas/CodeAtlasEcmaIndexer.Lexer.cs',
    'v2/tests/CodingAssistant.CodeAtlas.Tests/CausalInvestigationTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalCommissioningTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalPersistentReceiptTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalOwnerPreparationTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalDispatchTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalCohortPreflightTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalCohortOrchestrationTests.cs',
    'v2/tests/CodingAssistant.Host.Tests/D12CausalOwnerEntryTests.cs',
    'v2/Invoke-V8D12CausalCohort.ps1'
)
$changed = @(Git @('diff','--name-only',$baseline,$ExpectedCommit))
if (@($changed | Where-Object { $_ -cnotin $allowed }).Count -or
    @($allowed | Where-Object { $_ -cnotin $changed }).Count) { throw 'D12.3 exact foundation delta mismatch' }
if (Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_|^NODE_|^OPENSSL_(CONF|MODULES)$' }) {
    throw 'Clear existing qualification and Node overrides'
}
$readbackRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12HostBoundRecovery'
if (!$AcceptedReadback) {
    $matches = @(Get-ChildItem -LiteralPath $readbackRoot -Filter 'd12-host-bound-recovery-validation.json' -Recurse -File |
        Where-Object {
            $data = ReadJson $_.FullName
            $data.commit -ceq $baseline -and $data.status -ceq 'Passed' -and
                $data.marker -ceq 'V8_D12_CONTINUATION_EVIDENCE_READBACK_PASS' -and
                $data.liveSha256 -ceq '1cbfdb1f7a4be22bb1e7b8a6cde69e7baae6b92db7162231e4c9d22c0888459b'
        })
    if ($matches.Count -ne 1) { throw "Expected one exact accepted D12.2C readback; found $($matches.Count). Supply -AcceptedReadback if ambiguous." }
    $AcceptedReadback = $matches[0].FullName
}
$validation = ReadJson $AcceptedReadback
if ($validation.commit -cne $baseline -or $validation.status -cne 'Passed' -or
    $validation.marker -cne 'V8_D12_CONTINUATION_EVIDENCE_READBACK_PASS' -or
    $validation.liveSha256 -cne '1cbfdb1f7a4be22bb1e7b8a6cde69e7baae6b92db7162231e4c9d22c0888459b') {
    throw 'Invalid accepted D12.2C readback'
}
$report = ReadJson $validation.privateReview
if ((Hash $validation.privateReview) -cne $validation.reportSha256 -or
    (Hash $validation.reviewPacket) -cne $validation.reviewPacketSha256 -or
    $report.reviewPacketSha256 -cne $validation.reviewPacketSha256 -or
    $report.stage -cne 'AwaitingIndependentSemanticAdjudication' -or
    $report.acceptedRounds -ne 16 -or $report.protocolAcceptedRounds -ne 2 -or $report.resolvedRounds -ne 0) {
    throw 'D12.2C retained report/packet mismatch'
}
foreach ($flag in @('actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
    if ($report.$flag -ne $false) { throw "Unexpected historical authority flag: $flag" }
}
$actualMatches = @(Get-ChildItem -LiteralPath $readbackRoot -Filter 'd12-host-bound-recovery-validation.json' -Recurse -File |
    Where-Object { (Hash $_.FullName) -ceq $report.actualValidationSha256 })
if ($actualMatches.Count -ne 1) { throw 'Expected one exact consumed actual validation' }
$actualValidationPath = $actualMatches[0].FullName
$actual = ReadJson $actualValidationPath
if ($actual.commit -cne 'e6700a2fa4ed634539aa11a831f4f83b1715880c' -or
    $actual.status -cne 'Passed' -or $actual.marker -cne 'V8_D12_CONTINUATION_INVESTIGATION_REVIEW_REQUIRED' -or
    $actual.liveSha256 -cne $validation.liveSha256 -or $actual.reportSha256 -cne $report.actualReportSha256 -or
    (Hash $actual.privateReview) -cne $report.actualReportSha256) { throw 'Consumed actual continuation mismatch' }
$database = Join-Path (Split-Path -Parent $actual.privateReview) 'continuation-private-host\codingassistant-v2.db'
if ((Hash $database) -cne $report.actualDatabaseSha256 -or
    (Test-Path -LiteralPath ($database+'-wal')) -or (Test-Path -LiteralPath ($database+'-shm'))) {
    throw 'Consumed actual database mismatch or active sidecar'
}
$fixedDirectory = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalCommission') $validation.liveSha256
if (Test-Path -LiteralPath $fixedDirectory) { throw 'Existing causal commission directory; no replay' }
$inputs = @($AcceptedReadback,$validation.privateReview,$validation.reviewPacket,$actualValidationPath,$actual.privateReview,$database)
if (!$AcceptedPreparation) {
    $priorRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalInvestigation'
    $priorMatches = @(Get-ChildItem -LiteralPath $priorRoot -Filter 'd12-3-owner-preparation-validation.json' -Recurse -File |
        Where-Object {
            $candidate = ReadJson $_.FullName
            $candidate.commit -ceq '3e12ecaad94c04b9c835712f2ed4b060ca2b7174' -and $candidate.status -ceq 'Passed' -and
                $candidate.marker -ceq 'V8_D12_CAUSAL_OWNER_PREPARATION_PASS'
        })
    if ($priorMatches.Count -ne 1) { throw 'Expected one accepted owner preparation; supply -AcceptedPreparation if ambiguous' }
    $AcceptedPreparation = $priorMatches[0].FullName
}
$prior = ReadJson $AcceptedPreparation
if ($prior.commit -cne '3e12ecaad94c04b9c835712f2ed4b060ca2b7174' -or $prior.status -cne 'Passed' -or
    $prior.marker -cne 'V8_D12_CAUSAL_OWNER_PREPARATION_PASS' -or
    (Hash $prior.privatePreparation) -cne $prior.preparationSha256) { throw 'Invalid accepted owner preparation' }
$priorPrepared = ReadJson $prior.privatePreparation
if ($priorPrepared.stage -cne 'ModelFreeCausalPreparation' -or
    $priorPrepared.historicalReadbackSha256 -cne (Hash $AcceptedReadback) -or
    $priorPrepared.historicalPacketSha256 -cne $validation.reviewPacketSha256 -or
    $priorPrepared.actualDatabaseSha256 -cne $report.actualDatabaseSha256 -or
    $priorPrepared.authorizationReady -ne $false -or $priorPrepared.authorizationConsumed -ne $false) {
    throw 'Accepted owner preparation evidence mismatch'
}
$inputs += @($AcceptedPreparation,$prior.privatePreparation)
if (!$AcceptedDispatch) {
    $dispatchMatches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalInvestigation') -Filter 'd12-3-dispatch-validation.json' -Recurse -File |
        Where-Object {
            $candidate = ReadJson $_.FullName
            $candidate.commit -ceq '8aa95d6791966fabf86aa6918f4c4f552e4b3065' -and $candidate.status -ceq 'Passed' -and
                $candidate.marker -ceq 'V8_D12_CAUSAL_DISPATCH_PASS'
        })
    if ($dispatchMatches.Count -ne 1) { throw 'Expected one accepted dispatch validation; supply -AcceptedDispatch if ambiguous' }
    $AcceptedDispatch = $dispatchMatches[0].FullName
}
$dispatch = ReadJson $AcceptedDispatch
if ($dispatch.commit -cne '8aa95d6791966fabf86aa6918f4c4f552e4b3065' -or $dispatch.status -cne 'Passed' -or
    $dispatch.marker -cne 'V8_D12_CAUSAL_DISPATCH_PASS' -or
    (Hash $dispatch.privatePreparation) -cne $dispatch.preparationSha256 -or
    (Hash $dispatch.privatePromptManifest) -cne $dispatch.promptManifestSha256 -or
    $dispatch.preparationSha256 -cne $prior.preparationSha256) { throw 'Invalid accepted dispatch evidence' }
$inputs += @($AcceptedDispatch,$dispatch.privatePreparation,$dispatch.privatePromptManifest)
if (!$AcceptedCohortPreflight) {
    $cohortMatches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalInvestigation') -Filter 'd12-3-cohort-preflight-validation.json' -Recurse -File |
        Where-Object {
            $candidate = ReadJson $_.FullName
            $candidate.commit -ceq 'd66e90c23fbc76dcee6c29bbb2be6ea0d908c2e3' -and $candidate.status -ceq 'Passed' -and
                $candidate.marker -ceq 'V8_D12_CAUSAL_COHORT_PREFLIGHT_PASS'
        })
    if ($cohortMatches.Count -ne 1) { throw 'Expected one accepted cohort preflight; supply -AcceptedCohortPreflight if ambiguous' }
    $AcceptedCohortPreflight = $cohortMatches[0].FullName
}
$priorCohort = ReadJson $AcceptedCohortPreflight
if ($priorCohort.commit -cne 'd66e90c23fbc76dcee6c29bbb2be6ea0d908c2e3' -or
    $priorCohort.status -cne 'Passed' -or $priorCohort.marker -cne 'V8_D12_CAUSAL_COHORT_PREFLIGHT_PASS' -or
    (Hash $priorCohort.privateCohortPreflight) -cne $priorCohort.cohortPreflightSha256) { throw 'Invalid accepted cohort preflight' }
$priorCohortReport = ReadJson $priorCohort.privateCohortPreflight
if ($priorCohortReport.bindingSha256 -cne $priorCohort.cohortBindingSha256 -or
    $priorCohortReport.binding.dispatchValidationSha256 -cne (Hash $AcceptedDispatch) -or
    $priorCohortReport.binding.preparationSha256 -cne $dispatch.preparationSha256 -or
    $priorCohortReport.binding.promptManifestSha256 -cne $dispatch.promptManifestSha256) { throw 'Accepted cohort evidence mismatch' }
$inputs += @($AcceptedCohortPreflight,$priorCohort.privateCohortPreflight)
if (!$AcceptedOrchestration) {
    $orchestrationMatches = @(Get-ChildItem -LiteralPath (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalInvestigation') -Filter 'd12-3-cohort-orchestration-validation.json' -Recurse -File |
        Where-Object {
            $candidate = ReadJson $_.FullName
            $candidate.commit -ceq 'fa66b7d407ed989551e1652861c23614201b00c2' -and $candidate.status -ceq 'Passed' -and
                $candidate.marker -ceq 'V8_D12_CAUSAL_COHORT_ORCHESTRATION_PASS'
        })
    if ($orchestrationMatches.Count -ne 1) { throw 'Expected one accepted orchestration; supply -AcceptedOrchestration if ambiguous' }
    $AcceptedOrchestration = $orchestrationMatches[0].FullName
}
$orchestration = ReadJson $AcceptedOrchestration
if ($orchestration.commit -cne 'fa66b7d407ed989551e1652861c23614201b00c2' -or
    $orchestration.status -cne 'Passed' -or $orchestration.marker -cne 'V8_D12_CAUSAL_COHORT_ORCHESTRATION_PASS' -or
    (Hash $orchestration.privateCohortPreflight) -cne $orchestration.cohortPreflightSha256 -or
    (Hash $orchestration.privatePreparation) -cne $dispatch.preparationSha256 -or
    (Hash $orchestration.privatePromptManifest) -cne $dispatch.promptManifestSha256) { throw 'Invalid accepted orchestration' }
$inputs += @($AcceptedOrchestration,$orchestration.privateCohortPreflight,$orchestration.privatePreparation,$orchestration.privatePromptManifest)
$before = @{}
foreach ($path in $inputs) { $before[$path] = Hash $path }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-D12CausalInvestigation') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out | Out-Null
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); retainedHashes=$before; actualInferenceRequested=$false; generatedSourceExecuted=$false; repairAuthorized=$false; executionEnabled=$false; runtimeQualified=$false; productAccepted=$false}
function SaveState {
    $state | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath (Join-Path $out 'd12-3-owner-entry-validation.json') -Encoding UTF8
}
function RunStage([string]$Name,[string[]]$Arguments) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; arguments=$Arguments; exitCode=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    SaveState
    Write-Host ">> $Name | dotnet $($Arguments -join ' ')"
    $p = $null
    try {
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
Write-Host "Repository: $root"
Write-Host "Branch: $branch | commit: $ExpectedCommit"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Accepted readback: $AcceptedReadback"
Write-Host "Evidence directory: $out"
$oldReuse = [Environment]::GetEnvironmentVariable('MSBUILDDISABLENODEREUSE','Process')
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    $liveLauncher = Join-Path $v2 'Invoke-V8D12CausalCohort.ps1'
    $tokens = $null
    $parseErrors = $null
    $null = [System.Management.Automation.Language.Parser]::ParseFile($liveLauncher,[ref]$tokens,[ref]$parseErrors)
    if ($parseErrors.Count -gt 0) {
        $parseErrors | Format-List | Out-Host
        throw 'Actual cohort launcher syntax validation failed'
    }
    $state['actualLauncherSyntaxPassed'] = $true
    SaveState
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    try {
        $env:CA_V8_D12_3_FROZEN_PACKET = $validation.reviewPacket
        RunStage 'causal-fixture' @('test','--project','tests/CodingAssistant.CodeAtlas.Tests','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        Remove-Item Env:CA_V8_D12_3_FROZEN_PACKET -ErrorAction SilentlyContinue
    }
    foreach ($test in @('D12_3_catalog_and_projection_bind_exact_source_and_generic_state','D12_3_selection_rejects_invented_evidence_and_bounds_correction','D12_3_retained_packet_reproduces_frozen_causal_candidates','D12_3_independent_readback_reconstructs_rounds_and_rejects_replay','D12_3_requirement_forwarding_traces_bind_specific_events_and_markup','D12_3_causal_prompt_binds_complete_source_and_recomputed_corrections')) {
        if (!(Select-String -LiteralPath (Join-Path $out 'causal-fixture.stdout.txt') -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'(?:\s*\(|\()') -Quiet)) { throw "Missing explicit passing test: $test" }
    }
    RunStage 'causal-provider-wire' @('test','--project','tests/CodingAssistant.Agents.Tests','--no-build','--output','Detailed','--no-progress','--no-ansi')
    foreach ($test in @('D12_3_causal_wire_uses_exact_schema_and_preserves_answer','D12_3_causal_wire_rejects_incomplete_and_tool_responses','D12_3_causal_purpose_cannot_dispatch_through_generic_invoker')) {
        if (!(Select-String -LiteralPath (Join-Path $out 'causal-provider-wire.stdout.txt') -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'(?:\s*\(|\()') -Quiet)) { throw "Missing causal provider control: $test" }
    }
    RunStage 'architecture' @('test','--project','tests/CodingAssistant.Architecture.Tests','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'historical-host-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_2C_host_bound_recovery_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'historical-host-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_2C_host_bound_recovery_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing historical controls pass' }
    RunStage 'causal-commission-controls' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_causal_commission_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-commission-controls.stdout.txt') -Pattern '^\s*passed .*\.D12_3_causal_commission_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing causal commission controls pass' }
    RunStage 'causal-persistent-receipt' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_causal_persistent_receipt_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-persistent-receipt.stdout.txt') -Pattern '^\s*passed .*\.D12_3_causal_persistent_receipt_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing causal persistent receipt controls pass' }
    RunStage 'causal-receipt-bound-dispatch' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_causal_receipt_bound_dispatch_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-receipt-bound-dispatch.stdout.txt') -Pattern '^\s*passed .*\.D12_3_causal_receipt_bound_dispatch_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing causal receipt-bound dispatch controls pass' }
    RunStage 'causal-cohort-claim' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_causal_cohort_claim_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-cohort-claim.stdout.txt') -Pattern '^\s*passed .*\.D12_3_causal_cohort_claim_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing causal cohort claim controls pass' }
    RunStage 'causal-cohort-orchestration' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_causal_cohort_orchestration_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-cohort-orchestration.stdout.txt') -Pattern '^\s*passed .*\.D12_3_causal_cohort_orchestration_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing causal cohort orchestration controls pass' }
    RunStage 'causal-fixed-identity' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_fixed_commission_identity_controls','--output','Detailed','--no-progress','--no-ansi')
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-fixed-identity.stdout.txt') -Pattern '^\s*passed .*\.D12_3_fixed_commission_identity_controls(?:\s*\(|\()' -Quiet)) { throw 'Missing fixed identity pass' }
    $preparation = Join-Path (Join-Path $out 'private-review') 'causal-preparation.json'
    $promptManifest = Join-Path (Join-Path $out 'private-review') 'causal-prompt-manifest.json'
    $values = @{
        CA_V8_D12_3_PROMPT_OUTPUT = $promptManifest
        CA_V8_D12_3_PREP_PACKET = $validation.reviewPacket
        CA_V8_D12_3_PREP_VALIDATION = $AcceptedReadback
        CA_V8_D12_3_PREP_REPORT = $validation.privateReview
        CA_V8_D12_3_PREP_ACTUAL_REPORT = $actual.privateReview
        CA_V8_D12_3_PREP_DATABASE = $database
        CA_V8_D12_3_PREP_OUTPUT = $preparation
    }
    try {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$values[$key],'Process') }
        RunStage 'causal-owner-preparation' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_owner_causal_preparation','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-owner-preparation.stdout.txt') -Pattern '^\s*passed .*\.D12_3_owner_causal_preparation(?:\s*\(|\()' -Quiet) -or
        !(Test-Path -LiteralPath $preparation -PathType Leaf)) { throw 'Missing exact owner preparation evidence' }
    $prepared = ReadJson $preparation
    if ($prepared.stage -cne 'ModelFreeCausalPreparation' -or $prepared.historicalLiveSha256 -cne $validation.liveSha256 -or
        $prepared.historicalReadbackSha256 -cne $before[$AcceptedReadback] -or
        $prepared.historicalPacketSha256 -cne $validation.reviewPacketSha256 -or
        $prepared.actualDatabaseSha256 -cne $report.actualDatabaseSha256 -or
        $prepared.plans.Count -ne 7 -or $prepared.maximumRounds -ne 21 -or
        $prepared.fixedDirectory -ine $fixedDirectory -or (Test-Path -LiteralPath $fixedDirectory)) {
        throw 'Owner causal preparation binding mismatch'
    }
    foreach ($flag in @('authorizationReady','authorizationConsumed','actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
        if ($prepared.$flag -ne $false) { throw "Unexpected preparation flag: $flag" }
    }
    if ((Hash $preparation) -cne $prior.preparationSha256 -or $prepared.schemaSha256 -cne $priorPrepared.schemaSha256) {
        throw 'Provider integration changed the accepted preparation or schema binding'
    }
    $prompts = ReadJson $promptManifest
    if ($prompts.stage -cne 'ModelFreeCausalPromptManifest' -or
        $prompts.preparationSha256 -cne $prior.preparationSha256 -or $prompts.schemaSha256 -cne $prepared.schemaSha256 -or
        $prompts.plans.Count -ne 7 -or $prompts.maximumRounds -ne 21) { throw 'Prompt manifest binding mismatch' }
    foreach ($flag in @('authorizationReady','authorizationConsumed','actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled')) {
        if ($prompts.$flag -ne $false) { throw "Unexpected prompt manifest flag: $flag" }
    }
    foreach ($plan in $prompts.plans) {
        $match = @($prepared.plans | Where-Object { $_.binding.criterionId -ceq $plan.criterionId })
        if ($match.Count -ne 1 -or $match[0].bindingSha256 -cne $plan.bindingSha256 -or
            $plan.rounds.Count -ne 3 -or $plan.rounds[0].assignmentSha256 -cne $match[0].initialAssignmentSha256) {
            throw 'Prompt criterion binding mismatch'
        }
        foreach ($round in $plan.rounds) {
            if ($round.promptSha256 -cnotmatch '^[a-f0-9]{64}$' -or $round.totalUtf8Bytes -lt 1 -or
                $round.totalUtf8Bytes -gt 42000 -or $round.messageCount -lt 1 -or $round.messageCount -gt 24) {
                throw 'Prompt budget or digest mismatch'
            }
        }
    }
    if ((Hash $preparation) -cne $dispatch.preparationSha256 -or (Hash $promptManifest) -cne $dispatch.promptManifestSha256) {
        throw 'Accepted dispatch preparation or prompt manifest changed'
    }
    $cohort = Join-Path (Join-Path $out 'private-review') 'causal-cohort-preflight.json'
    $cohortValues = @{
        CA_V8_D12_3_COHORT_OUTPUT = $cohort
        CA_V8_D12_3_COHORT_DISPATCH = $AcceptedDispatch
        CA_V8_D12_3_COHORT_PREPARATION = $preparation
        CA_V8_D12_3_COHORT_PROMPTS = $promptManifest
        CA_V8_D12_3_COHORT_COMMIT = $ExpectedCommit
    }
    try {
        foreach ($key in $cohortValues.Keys) { [Environment]::SetEnvironmentVariable($key,$cohortValues[$key],'Process') }
        RunStage 'causal-owner-cohort-preflight' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_owner_causal_cohort_preflight','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $cohortValues.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-owner-cohort-preflight.stdout.txt') -Pattern '^\s*passed .*\.D12_3_owner_causal_cohort_preflight(?:\s*\(|\()' -Quiet) -or
        !(Test-Path -LiteralPath $cohort -PathType Leaf)) { throw 'Missing owner cohort preflight evidence' }
    $cohortReport = ReadJson $cohort
    if ($cohortReport.stage -cne 'ModelFreeCausalCohortPreflight' -or
        $cohortReport.binding.commit -cne $ExpectedCommit -or $cohortReport.binding.historicalLiveSha256 -cne $validation.liveSha256 -or
        $cohortReport.binding.dispatchValidationSha256 -cne $before[$AcceptedDispatch] -or
        $cohortReport.binding.preparationSha256 -cne $dispatch.preparationSha256 -or
        $cohortReport.binding.promptManifestSha256 -cne $dispatch.promptManifestSha256 -or
        $cohortReport.binding.databaseSha256 -cne $report.actualDatabaseSha256 -or
        $cohortReport.binding.slots.Count -ne 7 -or $cohortReport.binding.maximumRounds -ne 21 -or
        $cohortReport.bindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $cohortReport.observedServerVersion -cne $prepared.serverVersion -or
        $cohortReport.observedModelDigest -cne $prepared.modelDigest -or
        $cohortReport.fixedDirectory -ine $fixedDirectory -or (Test-Path -LiteralPath $fixedDirectory)) {
        throw 'Causal cohort preflight binding mismatch'
    }
    foreach ($flag in @('authorizationReady','authorizationConsumed','actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
        if ($cohortReport.$flag -ne $false) { throw "Unexpected cohort preflight flag: $flag" }
    }
    foreach ($property in @('historicalLiveSha256','dispatchValidationSha256','preparationSha256','promptManifestSha256','databaseSha256','model','modelDigest','serverVersion','maximumRounds')) {
        if ($cohortReport.binding.$property -cne $priorCohortReport.binding.$property) { throw "Cohort binding changed: $property" }
    }
    if (($cohortReport.binding.slots | ConvertTo-Json -Depth 10 -Compress) -cne ($priorCohortReport.binding.slots | ConvertTo-Json -Depth 10 -Compress)) {
        throw 'Accepted cohort slots changed'
    }
    $entry = Join-Path (Join-Path $out 'private-review') 'causal-owner-entry.json'
    $entryValues = @{
        CA_V8_D12_3_ENTRY_OUTPUT = $entry
        CA_V8_D12_3_ENTRY_MODE = 'Preview'
        CA_V8_D12_3_ENTRY_COMMIT = $ExpectedCommit
        CA_V8_D12_3_ENTRY_ORCHESTRATION = $AcceptedOrchestration
    }
    try {
        foreach ($key in $entryValues.Keys) { [Environment]::SetEnvironmentVariable($key,$entryValues[$key],'Process') }
        RunStage 'causal-owner-entry' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','D12_3_owner_causal_entry','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($key in $entryValues.Keys) { [Environment]::SetEnvironmentVariable($key,$null,'Process') }
    }
    if (!(Select-String -LiteralPath (Join-Path $out 'causal-owner-entry.stdout.txt') -Pattern '^\s*passed .*\.D12_3_owner_causal_entry(?:\s*\(|\()' -Quiet) -or
        !(Test-Path -LiteralPath $entry -PathType Leaf)) { throw 'Missing exact owner entry preview' }
    $entryReport = ReadJson $entry
    if ($entryReport.stage -cne 'AwaitingExactActualCausalAuthorization' -or
        $entryReport.entry.cohort.commit -cne $ExpectedCommit -or
        $entryReport.entry.orchestrationValidationSha256 -cne $before[$AcceptedOrchestration] -or
        $entryReport.entry.orchestrationReportSha256 -cne $orchestration.cohortPreflightSha256 -or
        $entryReport.entry.cohort.historicalLiveSha256 -cne $validation.liveSha256 -or
        $entryReport.entrySha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $entryReport.confirmation -cne ('AUTHORIZE D12.3 ACTUAL CAUSAL INVESTIGATION ONLY '+$entryReport.entrySha256) -or
        $entryReport.maximumRounds -ne 21 -or (Test-Path -LiteralPath $fixedDirectory)) { throw 'Owner entry preview mismatch' }
    foreach ($flag in @('authorizationConsumed','actualInferenceRequested','generatedSourceExecuted','repairAuthorized','executionEnabled','runtimeQualified','productAccepted')) {
        if ($entryReport.$flag -ne $false) { throw "Unexpected owner entry flag: $flag" }
    }
    $state['privateOwnerEntry'] = $entry
    $state['ownerEntrySha256'] = Hash $entry
    $state['entryBindingSha256'] = $entryReport.entrySha256
    $state['acceptedOrchestration'] = $AcceptedOrchestration
    $state['acceptedOrchestrationSha256'] = $before[$AcceptedOrchestration]
    $state['acceptedCohortPreflightSha256'] = $before[$AcceptedCohortPreflight]
    $state['privateCohortPreflight'] = $cohort
    $state['cohortPreflightSha256'] = Hash $cohort
    $state['cohortBindingSha256'] = $cohortReport.bindingSha256
    $state['observedServerVersion'] = $cohortReport.observedServerVersion
    $state['privatePromptManifest'] = $promptManifest
    $state['promptManifestSha256'] = Hash $promptManifest
    $state['acceptedPreparationSha256'] = $prior.preparationSha256
    $state['schemaSha256'] = $prepared.schemaSha256
    $state['privatePreparation'] = $preparation
    $state['preparationSha256'] = Hash $preparation
    $state['fixedCommissionDirectory'] = $fixedDirectory
    $state['maximumRounds'] = $prepared.maximumRounds
    foreach ($path in $inputs) {
        if ((Hash $path) -cne $before[$path]) { throw 'Historical evidence changed' }
    }
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_D12_CAUSAL_OWNER_ENTRY_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
    Write-Host "Owner authorization preview: $entry"
    Write-Host "Confirmation (not consumed): $($entryReport.confirmation)"
} catch {
    $state.status = 'Failed'
    $state.error = $_.Exception.Message
    $state.marker = 'V8_D12_CAUSAL_OWNER_ENTRY_FAIL'
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
