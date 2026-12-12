# Consolidated AO4 owner-local validation. No production execution, model pulls, or cloud inference.
# Successful validation is evidence for review; it is not final AO4 milestone acceptance.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$PlannerModel = 'qwen3.5:9b',
    [string]$CoderModel = 'qwen2.5-coder:14b',
    [string]$ReviewerModel = 'qwen3.5:9b',
    [string]$QaModel = 'qwen3.6:35b-a3b',
    [string]$EmbeddingModel = 'nomic-embed-text:v1.5',
    [switch]$AuthorizeActualLocalInference,
    [string]$ResumeEvidenceDirectory,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO4Acceptance')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/ao4-six-role-observability'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain','--untracked-files=all')) { throw 'Dirty worktree' }
}
try {
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant'
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) { throw 'Wrong worktree: use the consolidated CodingAssistant checkout' }
$gitRoot = (Git @('rev-parse','--show-toplevel')).Replace('/','\')
if ([IO.Path]::GetFullPath($gitRoot) -ine [IO.Path]::GetFullPath($root)) { throw 'Git repository root mismatch' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
# Do not inherit explicit owner-host qualification opt-ins from another terminal workflow.
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' })
if ($optIns.Count -gt 0) { throw "Unset explicit CA_ opt-in flags before model-free validation: $($optIns.Name -join ', ')" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Evidence must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
} catch {
    Write-Host 'AO4_VALIDATION_FAIL' -ForegroundColor Red
    throw
}
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$false; executionEnabled=$false; pins=$null; actualReport=$null}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ao4-acceptance-evidence.json') -Encoding UTF8 }
# Only the exact pre-amendment owner attempt is eligible for retained-evidence continuation.
# The amendment changes this runner and documentation only; all executable sources/test
# fixtures are identical. Rebuild locally before executing the remaining live test.
$resume = $null
$resumeRoot = $null
$resumeCommit = 'b8c462ec21f76c5fd208a892bf325336e706dd13'
function EvidenceHash([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}
function CopyRetained([string]$Name,[string]$ExpectedHash = '') {
    $source = Join-Path $resumeRoot $Name
    if (!(Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing retained file: $Name" }
    $hash = EvidenceHash $source
    if ($ExpectedHash -and $hash -cne $ExpectedHash) { throw "Retained hash mismatch: $Name" }
    $destination = Join-Path $out $Name
    Copy-Item -LiteralPath $source -Destination $destination
    if ((EvidenceHash $destination) -cne $hash) { throw "Retained copy mismatch: $Name" }
    return $hash
}
function RunStage([string]$Name,[string[]]$Arguments,[string]$Executable = 'dotnet.exe',[string]$WorkingDirectory = $v2) {
    $stdout = Join-Path $out ($Name+'.stdout.txt')
    $stderr = Join-Path $out ($Name+'.stderr.txt')
    $row = [ordered]@{name=$Name; executable=$Executable; workingDirectory=$WorkingDirectory; arguments=$Arguments; exitCode=$null; seconds=$null; stdout=$stdout; stderr=$stderr}
    $state.stages += $row
    if ($null -ne $resume -and $Name -ne 'build' -and $Name -ne 'actual-local-ao4') {
        $matches = @($resume.stages | Where-Object { $_.name -ceq $Name })
        if ($matches.Count -ne 1) { throw "Retained stage missing or ambiguous: $Name" }
        $old = $matches[0]
        if ($old.executable -ine $Executable -or $old.workingDirectory -ine $WorkingDirectory -or
            (ConvertTo-Json -InputObject @($old.arguments) -Compress) -cne (ConvertTo-Json -InputObject @($Arguments) -Compress) -or
            $null -eq $old.exitCode -or ($old.exitCode -ne 0 -and ($Name -cne 'paired-six-role-model-free-overhead' -or $old.exitCode -ne 2))) {
            throw "Retained stage mismatch: $Name"
        }
        if ($old.stdout -ine (Join-Path $resumeRoot ($Name+'.stdout.txt')) -or
            $old.stderr -ine (Join-Path $resumeRoot ($Name+'.stderr.txt'))) { throw "Retained log location mismatch: $Name" }
        $row.stdoutSha256 = CopyRetained ($Name+'.stdout.txt')
        $row.stderrSha256 = CopyRetained ($Name+'.stderr.txt')
        $row.exitCode = $old.exitCode
        $row.seconds = $old.seconds
        $row.disposition = 'Retained'
        $row.sourceCommit = $resumeCommit
        SaveState
        Write-Host "Retained $Name | historical exit $($row.exitCode)"
        if ($row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
        return
    }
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
$prior = @{}
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    if ($ResumeEvidenceDirectory) {
        $resumeRoot = [IO.Path]::GetFullPath($ResumeEvidenceDirectory)
        $expectedEvidence = Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO4Acceptance\b8c462ec21f7-a887300cdca345839247fb782d775aba'
        if ($resumeRoot -ine $expectedEvidence) { throw 'Resume is limited to the exact owner-retained AO4 attempt' }
        if ((Git @('merge-base',$resumeCommit,$ExpectedCommit)) -cne $resumeCommit) { throw 'Retained commit is not an ancestor' }
        $allowedChanges = @('v2/Test-AO4Acceptance.ps1','v2/docs/AO4_IMPLEMENTATION_PLAN.md','docs/CURRENT_HANDOFF.md','docs/AET_PROGRESS.md','docs/AET_ROADMAP.md')
        $changed = @(Git @('diff','--name-only',$resumeCommit,$ExpectedCommit))
        if ($changed.Count -lt 1 -or @($changed | Where-Object { $_ -cnotin $allowedChanges }).Count -ne 0) { throw 'Executable sources or fixtures changed; retained evidence ineligible' }
        $oldState = Join-Path $resumeRoot 'ao4-acceptance-evidence.json'
        $resume = Get-Content -LiteralPath $oldState -Raw | ConvertFrom-Json
        $stageNames = @('format','build','backend','ef','frontend-install','frontend-audit-production','frontend-audit','frontend-unit','frontend-build','frontend-browser','real-host-browser-budgets','paired-six-role-model-free-overhead')
        if ($resume.commit -cne $resumeCommit -or $resume.branch -cne $branch -or $resume.repository -ine $root -or
            $resume.status -cne 'Failed' -or $resume.marker -cne 'AO4_VALIDATION_FAIL' -or
            $resume.error -cne 'Stage paired-six-role-model-free-overhead failed: 2' -or
            $resume.actualInferenceRequested -ne $false -or $resume.executionEnabled -ne $false -or $resume.schemaChange -ne $false -or
            (@($resume.stages | ForEach-Object { $_.name }) -join ',') -cne ($stageNames -join ',') -or
            @($resume.stages | Where-Object { $_.name -cne $stageNames[-1] -and ($null -eq $_.exitCode -or $_.exitCode -ne 0) }).Count -ne 0 -or
            $resume.stages[-1].exitCode -ne 2) { throw 'Retained acceptance state mismatch' }
        $state.retainedEvidence = [ordered]@{commit=$resumeCommit; directory=$resumeRoot; stateSha256=(EvidenceHash $oldState); changedPaths=$changed; originalMarker=$resume.marker; originalError=$resume.error; pairedHashPreviouslyBound=$false}
        SaveState
    }
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    $matrix = Join-Path $out 'matrix'
    New-Item -ItemType Directory -Path $matrix | Out-Null
    if ($null -ne $resume) {
        if ($resume.matrix.directory -ine (Join-Path $resumeRoot 'matrix') -or @($resume.matrix.files).Count -eq 0) { throw 'Retained matrix index missing' }
        $actualFiles = @(Get-ChildItem -LiteralPath $resume.matrix.directory -File -Filter '*.json')
        $indexedNames = @($resume.matrix.files | ForEach-Object { $_.name } | Sort-Object)
        if (($indexedNames -join ',') -cne (@($actualFiles.Name | Sort-Object) -join ',')) { throw 'Retained matrix index mismatch' }
        foreach ($entry in $resume.matrix.files) {
            if ($entry.name -cnotmatch '^[A-Za-z0-9_.-]+\.json = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    if ($null -ne $resume) {
        if ($resume.browserReport -ine (Join-Path $resumeRoot 'ao4-browser-budgets.json') -or $resume.browserReportSha256 -cnotmatch '^[a-f0-9]{64}CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    if ($null -ne $resume) {
        # The old runner stopped at the timing assertion before binding the report hash.
        # Bind a new readback hash, not an invented historical hash; independent review remains required.
        $state.retainedEvidence.pairedReadbackSha256 = CopyRetained 'ao4-paired-role-overhead.json'
        SaveState
    }
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        try {
            RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
        } catch {
            $stage = $state.stages[-1]
            if ($stage.name -cne 'paired-six-role-model-free-overhead' -or $stage.exitCode -ne 2 -or
                $_.Exception.Message -cne 'Stage paired-six-role-model-free-overhead failed: 2' -or
                !(Test-Path -LiteralPath $pairedReport -PathType Leaf)) { throw }
            $log = (Get-Content -LiteralPath $stage.stdout -Raw) + "`n" + (Get-Content -LiteralPath $stage.stderr -Raw)
            if ($log -notmatch '(?m)^\s*failed\s+.*Paired_six_role_host_workloads_measure_operational_overhead' -or
                $log -notmatch 'AO4 paired median overhead exceeds the approved budget\.' -or
                $log -notmatch '(?m)^\s*total:\s*1\s*
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.warmupExcluded -ne $true -or $paired.hostStartupExcluded -ne $true -or
        $paired.profileSchemaVersion -ne 0 -or @($paired.profiles).Count -ne 0 -or
        @($paired.pairDifferencesMs).Count -ne 10) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $expectedRoles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($paired.roles).Count -ne 6 -or @($expectedRoles | Where-Object { $_ -cnotin $paired.roles }).Count -ne 0) { throw 'Paired role coverage mismatch' }
    $off = @($paired.offSamplesMs | Sort-Object)
    $on = @($paired.onSamplesMs | Sort-Object)
    foreach ($value in ($off + $on)) {
        if ($null -eq $value -or ($value -isnot [ValueType]) -or [double]::IsNaN([double]$value) -or [double]::IsInfinity([double]$value) -or $value -le 0) { throw 'Invalid paired timing sample' }
    }
    $offMedian = ([double]$off[4] + [double]$off[5]) / 2
    $onMedian = ([double]$on[4] + [double]$on[5]) / 2
    $added = $onMedian - $offMedian
    $allowed = [Math]::Max(100, $offMedian * .05)
    $targetMet = $added -le $allowed
    foreach ($field in @('offMedianMs','onMedianMs','addedMs','allowedMs')) {
        if ($null -eq $paired.$field -or [double]::IsNaN([double]$paired.$field) -or [double]::IsInfinity([double]$paired.$field)) { throw "Invalid paired metric: $field" }
    }
    if ([Math]::Abs($paired.offMedianMs - $offMedian) -gt .000001 -or
        [Math]::Abs($paired.onMedianMs - $onMedian) -gt .000001 -or
        [Math]::Abs($paired.addedMs - $added) -gt .000001 -or
        [Math]::Abs($paired.allowedMs - $allowed) -gt .000001 -or
        $paired.passed -isnot [bool] -or $paired.passed -ne $targetMet) { throw 'Paired timing arithmetic mismatch' }
    for ($i=0; $i -lt 10; $i++) {
        $difference = $paired.pairDifferencesMs[$i]
        if ($null -eq $difference -or [double]::IsNaN([double]$difference) -or [double]::IsInfinity([double]$difference) -or
            [Math]::Abs($difference - ($paired.onSamplesMs[$i] - $paired.offSamplesMs[$i])) -gt .000001) { throw 'Paired difference mismatch' }
    }
    $stage = $state.stages[-1]
    if (($targetMet -and $stage.exitCode -ne 0) -or
        (!$targetMet -and ($stage.exitCode -ne 2 -or $stage.timingAssertionOnly -ne $true))) { throw 'Paired test disposition mismatch' }
    $state.performanceTarget = [ordered]@{blocking=$false; met=$targetMet; addedMs=$added; allowedMs=$allowed; baselineMedianMs=$offMedian; enabledMedianMs=$onMedian; workloadEvidenceValidated=$true}
    if (!$targetMet) { Write-Warning "AO4 monitored timing target missed: $added ms vs $allowed ms. Original failing test exit retained; workload evidence valid." }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -or $entry.sha256 -cnotmatch '^[a-f0-9]{64} = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Invalid retained matrix index' }
            $null = CopyRetained ('matrix\'+$entry.name) $entry.sha256
        }
    }
    $prior['CA_AO4_MATRIX_DIRECTORY'] = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Retained browser report binding missing' }
        $null = CopyRetained 'ao4-browser-budgets.json' $resume.browserReportSha256
    }
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -or $entry.sha256 -cnotmatch '^[a-f0-9]{64} = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Invalid retained matrix index' }
            $null = CopyRetained ('matrix\'+$entry.name) $entry.sha256
        }
    }
    $prior['CA_AO4_MATRIX_DIRECTORY'] = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -or $log -notmatch '(?m)^\s*failed:\s*1\s*
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -or $entry.sha256 -cnotmatch '^[a-f0-9]{64} = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Invalid retained matrix index' }
            $null = CopyRetained ('matrix\'+$entry.name) $entry.sha256
        }
    }
    $prior['CA_AO4_MATRIX_DIRECTORY'] = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Retained browser report binding missing' }
        $null = CopyRetained 'ao4-browser-budgets.json' $resume.browserReportSha256
    }
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -or $entry.sha256 -cnotmatch '^[a-f0-9]{64} = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Invalid retained matrix index' }
            $null = CopyRetained ('matrix\'+$entry.name) $entry.sha256
        }
    }
    $prior['CA_AO4_MATRIX_DIRECTORY'] = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw }
            # Do not treat any other test failure or missing report as a warning.
            $stage.timingAssertionOnly = $true
        }
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -or $entry.sha256 -cnotmatch '^[a-f0-9]{64} = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Invalid retained matrix index' }
            $null = CopyRetained ('matrix\'+$entry.name) $entry.sha256
        }
    }
    $prior['CA_AO4_MATRIX_DIRECTORY'] = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Retained browser report binding missing' }
        $null = CopyRetained 'ao4-browser-budgets.json' $resume.browserReportSha256
    }
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -or $entry.sha256 -cnotmatch '^[a-f0-9]{64} = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Invalid retained matrix index' }
            $null = CopyRetained ('matrix\'+$entry.name) $entry.sha256
        }
    }
    $prior['CA_AO4_MATRIX_DIRECTORY'] = [Environment]::GetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY','Process')
    $env:CA_AO4_MATRIX_DIRECTORY = $matrix
    try {
        RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        [Environment]::SetEnvironmentVariable('CA_AO4_MATRIX_DIRECTORY',$prior['CA_AO4_MATRIX_DIRECTORY'],'Process')
    }
    $direct = @('ProductOwnerKnowledgeSpecification','SolutionArchitectKnowledgeRecommendation','TechnicalLeadKnowledgePlan','TechnicalLeadCommunication','TechnicalLeadDelegatedTriage','McpFixtureSelection','McpFixtureContinuation','LineageRecheck','IssueVerification','BehavioralContractReview')
    $pipeline = @('ProductOwnerInterview','ProductOwnerSpecification','SolutionArchitectRecommendation','TechnicalLeadPlan','TechnicalLeadReorganization','SoftwareEngineerImplementation','SoftwareEngineerRepair','DraftManifest','DraftFile','HtmlPreview','LeadFileReview','QaFileReview','RepairRecheck')
    $matrixFiles = @(Get-ChildItem -LiteralPath $matrix -File -Filter '*.json')
    $matrixRows = @($matrixFiles | ForEach-Object { Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json })
    foreach ($operation in ($direct + $pipeline)) {
        $terminal = if ($operation -cin $direct) { 'TransportReturned' } else { 'CandidateAccepted' }
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_HOST_OPERATION' -and $_.operation -ceq $operation -and $_.terminal -ceq $terminal -and @($_.evidence).Count -gt 0 })
        if ($matches.Count -lt 1) { throw "Missing matrix evidence: $operation / $terminal" }
        foreach ($entry in $matches) {
            foreach ($evidence in @($entry.evidence)) {
                $stages = @($evidence.stages)
                if ($evidence.invocationId -cnotmatch '^[a-f0-9]{32}$' -or $stages.Count -lt 3 -or $stages[0] -cne 'InvocationStarted' -or $stages[-1] -cne $terminal -or $evidence.linkedLeases -lt 1 -or $evidence.lastSequence -le $evidence.firstSequence) { throw "Invalid matrix evidence: $operation" }
            }
        }
    }
    foreach ($operation in @('DraftManifest','TechnicalLeadReorganization','SoftwareEngineerRepair')) {
        if (@($matrixRows | Where-Object { $_.operation -ceq $operation -and $_.terminal -ceq 'InvocationStopped' }).Count -lt 1) { throw "Missing rejection evidence: $operation" }
    }
    $ordinaryArtifacts = @{
        ProductOwnerInterview=2; ProductOwnerSpecification=1; SolutionArchitectRecommendation=2; TechnicalLeadPlan=1;
        TechnicalLeadReorganization=1; DraftManifest=2; DraftFile=4; HtmlPreview=1
    }
    $ordinaryHandoffs = @{
        ProductOwnerInterview=@(); ProductOwnerSpecification=@('SpecificationHandoff');
        SolutionArchitectRecommendation=@('ArchitectureProposalSaved'); TechnicalLeadPlan=@('PlanProposed','PlanApproved');
        TechnicalLeadReorganization=@('WorkPlanRevised'); DraftManifest=@(); DraftFile=@(); HtmlPreview=@()
    }
    foreach ($operation in $ordinaryArtifacts.Keys) {
        $matches = @($matrixRows | Where-Object { $_.classification -ceq 'MODEL_FREE_AO4_ORDINARY_ARTIFACT' -and $_.operation -ceq $operation })
        if ($matches.Count -ne 1 -or $matches[0].expectedCount -ne $ordinaryArtifacts[$operation] -or
            @($matches[0].evidence).Count -ne $ordinaryArtifacts[$operation]) { throw "Missing ordinary artifact evidence: $operation" }
        foreach ($receipt in @($matches[0].evidence)) {
            $status = if ($operation -ceq 'DraftManifest') { 'PersistedManifestDecision' } else { 'PersistedArtifact' }
            if ($receipt.Operation -cne $operation -or $receipt.LeaseId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.InvocationId -cnotmatch '^[a-f0-9]{32}$' -or $receipt.ProjectId -cnotmatch '^[a-f0-9]{32}$' -or
                $receipt.ArtifactSha256 -cnotmatch '^[a-f0-9]{64}$' -or $receipt.ReferenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                $receipt.EvidenceSequence -le 0 -or $receipt.Status -cne $status) { throw "Invalid ordinary artifact receipt: $operation" }
            $handoffs = @($receipt.Handoffs | ForEach-Object { $_.Kind })
            if (($handoffs -join ',') -cne (@($ordinaryHandoffs[$operation]) -join ',')) { throw "Missing exact handoff evidence: $operation" }
        }
    }
    $state.matrix = [ordered]@{directory=$matrix; operations=($direct+$pipeline); ordinaryArtifacts=$ordinaryArtifacts; files=@($matrixFiles | ForEach-Object { [ordered]@{name=$_.Name; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()} })}
    SaveState
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report absent or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = (Get-FileHash -LiteralPath $browserReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    $pairedReport = Join-Path $out 'ao4-paired-role-overhead.json'
    $pairedSettings = @{CA_AO4_PAIRED_QUALIFY='1'; CA_AO4_PAIRED_REPORT=$pairedReport}
    foreach ($name in $pairedSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$pairedSettings[$name],'Process')
    }
    try {
        RunStage 'paired-six-role-model-free-overhead' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Paired_six_role_host_workloads_measure_operational_overhead','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $pairedSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $pairedReport)) { throw 'Paired overhead report missing' }
    $paired = Get-Content -LiteralPath $pairedReport -Raw | ConvertFrom-Json
    if ($paired.passed -ne $true -or $paired.pairs -ne 10 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        $paired.equivalentSourceFingerprints -ne $true -or $paired.equivalentRoleLeaseStates -ne $true -or
        $paired.actualInference -ne $false -or $paired.browserConnected -ne $false -or
        $paired.completionMode -cne 'ExactDurableJobWait' -or $paired.balancedPairOrder -ne $true -or
        $paired.diagnosticProfiling -ne $false -or @($paired.observationCounts).Count -ne 10 -or
        @($paired.observationCounts | Where-Object { $_ -ne 45 }).Count -ne 0 -or
        @($paired.artifactCounts).Count -ne 10 -or @($paired.artifactCounts | Where-Object { $_ -ne 6 }).Count -ne 0 -or
        @($paired.offSamplesMs).Count -ne 10 -or @($paired.onSamplesMs).Count -ne 10 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
    $state.pairedReport = $pairedReport
    $state.pairedReportSha256 = (Get-FileHash -LiteralPath $pairedReport -Algorithm SHA256).Hash.ToLowerInvariant()
    SaveState
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AO4_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AO4_MODEL_FREE_ONLY: actual local inference was not authorized; AO4 remains open.' -ForegroundColor Yellow
        return
    }

    # Explicit switch authorizes only this disposable benign fixture. Inspect exact local pins,
    # never pull a model, never use a remote endpoint or substitute a model.
    Add-Type -AssemblyName System.Net.Http
    $handler = New-Object System.Net.Http.HttpClientHandler
    $handler.UseProxy = $false
    $handler.AllowAutoRedirect = $false
    $handler.UseCookies = $false
    $http = [System.Net.Http.HttpClient]::new($handler)
    try {
        $http.Timeout = [TimeSpan]::FromSeconds(10)
        $inventory = $http.GetStringAsync('http://127.0.0.1:11434/api/tags').GetAwaiter().GetResult() | ConvertFrom-Json
        $version = ($http.GetStringAsync('http://127.0.0.1:11434/api/version').GetAwaiter().GetResult() | ConvertFrom-Json).version
    } finally {
        $http.Dispose()
        $handler.Dispose()
    }
    function Pin([string]$Model) {
        if ($Model -match '(^cloud/|^remote/|:cloud$|-cloud$)' -or $Model -notmatch '^[A-Za-z0-9][A-Za-z0-9._/-]{0,119}(:[A-Za-z0-9][A-Za-z0-9._-]{0,63})?$') { throw 'Invalid local model tag' }
        $rows = @($inventory.models | Where-Object { $_.name -ceq $Model -and $_.size -gt 0 })
        if ($rows.Count -ne 1 -or $rows[0].digest -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or ambiguous local model: $Model" }
        return [string]$rows[0].digest
    }
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $pins = @{}
    foreach ($model in @($PlannerModel,$CoderModel,$ReviewerModel,$QaModel,$EmbeddingModel)) { $pins[$model] = Pin $model }
    $state.pins = [ordered]@{planner=$PlannerModel; coder=$CoderModel; reviewer=$ReviewerModel; qa=$QaModel; embedding=$EmbeddingModel; digests=$pins; ollamaVersion=$version}
    $state.pins | ConvertTo-Json -Depth 5 | Out-Host
    $report = Join-Path $out 'ao4-actual-local.json'
    $settings = @{
        CA_AO4_LIVE='1'; CA_AO4_COMMIT=$ExpectedCommit; CA_AO4_REPORT=$report;
        CA_AO4_PLANNER=$PlannerModel; CA_AO4_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AO4_CODER=$CoderModel; CA_AO4_CODER_DIGEST=$pins[$CoderModel];
        CA_AO4_REVIEWER=$ReviewerModel; CA_AO4_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AO4_QA=$QaModel; CA_AO4_QA_DIGEST=$pins[$QaModel];
        CA_AO4_EMBED_MODEL=$EmbeddingModel; CA_AO4_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AO4_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ao4' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_ao4_six_role_observation','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AO4_SIX_ROLE_OBSERVATIONS' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AO4 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        $matching = @($receipts | Where-Object {
            $_.role -ceq $role -and
            $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}$' -and
            $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}$' -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}$'
        })
        if ($matching.Count -lt 1) { throw "Missing pinned role receipt: $role" }
    }
    $mcp = $actual.mcp
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $observations = @($actual.observationEvidence)
    foreach ($role in $roles) {
        $provider = @($observations | Where-Object { $_.actor -ceq $role -and $_.payload.stage -ceq 'ProviderObserved' -and $_.payload.provider.outcome -ceq 'AnswerReturned' })
        if ($provider.Count -lt 1) { throw "Missing actual provider observations: $role" }
        foreach ($row in $provider) {
            $leaseId = $row.payload.leaseId
            if ($leaseId -cnotmatch '^[a-f0-9]{32}$') { throw "Invalid observed lease: $role" }
            $linked = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.Model -ceq $row.Model -and $_.SourceSha256 -ceq $row.SourceSha256 -and $_.Sequence -lt $row.Sequence -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.round -eq $row.payload.round -and $_.payload.leaseId -ceq $leaseId })
            if ($linked.Count -ne 1) { throw "Missing exact provider-to-lease link: $role" }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO4_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of retained operation matrix, ordinary artifact and handoff receipts, actual-local reports and performance evidence','Full operation-specific terminal and handoff evidence reconciliation; prior AO3 measurement limitations retained; explicit owner disposition')
    SaveState
    Write-Host "Paired overhead: $($paired.addedMs) ms | baseline median: $($paired.offMedianMs) ms | ordinary receipt counts: $($paired.artifactCounts -join ',')"
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
