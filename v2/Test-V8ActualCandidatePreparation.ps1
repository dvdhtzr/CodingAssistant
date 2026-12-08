# Actual local Ollama source generation and retained private review packages. No candidate launch.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidatePattern('^windows-static-web-[a-f0-9]{12}\.json$')][string]$TrustedReceiptName,
    [string]$ReceiptNames = $env:CODINGASSISTANT_TEST_PILOT_RECEIPTS,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ActualCandidatePreparation'),
    [switch]$Replacement,
    [string]$ResumeReport
)
$ErrorActionPreference = 'Stop'
if (!$Replacement) { throw 'Original cohort is retired; use -Replacement' }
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
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' })
if ($optIns.Count -gt 0) { throw "Unset existing explicit CA_ opt-ins: $($optIns.Name -join ', ')" }
if (Test-Path Env:CA_BEHAVIORAL_DRIVER_PINS_JSON) { throw 'Unset existing host driver configuration before disposable qualification' }
$receiptDirectory = Join-Path $env:LOCALAPPDATA 'CodingAssistant\qualifications'
$journal = Join-Path $env:LOCALAPPDATA 'CodingAssistant\pilot-attempts'
if (!(Test-Path -LiteralPath $journal -PathType Container) -or
    (Test-Path -LiteralPath (Join-Path $journal 'active'))) {
    throw 'Existing archived journal required; active journal blocks qualification. Do not modify it.'
}
# Select only if each of the ten exact historical stage/status pairs has one
# candidate; otherwise require the original explicit ordered selection.
$stages = @(
    @('AET-8-pilot-durable-lifecycle', 'PILOT_DURABLE_FIXED_CONTROL_PASS'),
    @('AET-8-pilot-negative-controls', 'PILOT_DURABLE_NEGATIVE_CONTROLS_PASS'),
    @('AET-8-pilot-real-interruption-controls', 'PILOT_REAL_INTERRUPTION_CONTROLS_PASS'),
    @('AET-8-pilot-durable-lifecycle', 'PILOT_BROWSER_BOUNDARY_PASS'),
    @('AET-8-pilot-build-controls', 'PILOT_BUILD_CONTROLS_PASS'),
    @('AET-8-pinned-dispatch-control', 'PILOT_PINNED_DISPATCH_PASS'),
    @('AET-8-pinned-dispatch-interruption-controls', 'PILOT_PINNED_INTERRUPTION_CONTROLS_PASS'),
    @('AET-8-windows-job-ownership', 'PILOT_JOB_OWNERSHIP_PASS'),
    @('AET-8-windows-job-fixed-io', 'PILOT_JOB_FIXED_IO_PASS'),
    @('AET-8-windows-job-io-interruptions', 'PILOT_JOB_IO_INTERRUPTION_PASS')
)

if ([string]::IsNullOrWhiteSpace($ReceiptNames)) {
    $candidates = @(
        Get-ChildItem -LiteralPath $receiptDirectory -File -Filter 'windows-static-web-*.json' |
            Where-Object { $_.Name -cmatch '^windows-static-web-[a-f0-9]{12}\.json$' -and
                $_.Length -le 1048576 -and -not ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) } |
            ForEach-Object {
                try {
                    $metadata = Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
                    if ($metadata.PSObject.Properties['stage'] -and $metadata.PSObject.Properties['status']) {
                        [pscustomobject]@{ Name = $_.Name; Stage = $metadata.stage; Status = $metadata.status }
                    }
                } catch {
                    # Unreadable files are not qualification evidence.
                }
            }
    )
    $selected = @()
    $ambiguous = $false
    foreach ($stage in $stages) {
        $matchesForStage = @($candidates | Where-Object { $_.Stage -ceq $stage[0] -and $_.Status -ceq $stage[1] })
        Write-Host "$($stage[0]) / $($stage[1]): $($matchesForStage.Count) candidate(s)"
        foreach ($match in $matchesForStage) { Write-Host "  $($match.Name)" }
        if ($matchesForStage.Count -ne 1) { $ambiguous = $true }
        else { $selected += $matchesForStage[0].Name }
    }
    if ($ambiguous) {
        throw 'Missing or ambiguous historical selection. Supply -ReceiptNames with the original ten semicolon-separated basenames, in the order above.'
    }
    $ReceiptNames = $selected -join ';'
}

$names = @($ReceiptNames.Split(';'))
if ($names.Count -ne 10 -or @($names | Select-Object -Unique).Count -ne 10 -or
    @($names | Where-Object { $_ -cnotmatch '^windows-static-web-[a-f0-9]{12}\.json$' }).Count -ne 0) {
    throw 'Exactly ten unique historical receipt basenames required.'
}
foreach ($name in $names) {
    if (-not (Test-Path -LiteralPath (Join-Path $receiptDirectory $name) -PathType Leaf)) {
        throw "Historical receipt missing: $name"
    }
}

$node = (Get-Command node.exe -ErrorAction Stop).Source
$docker = (Get-Command docker.exe -ErrorAction Stop).Source
$receiptRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant\qualifications'
function IsTrustedReceipt($file) {
    if ($file.Name -notmatch '^windows-static-web-[a-f0-9]{12}\.json$' -or $file.Length -gt 65536) { return $false }
    try {
        $item = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        return ($item.stage -ceq 'AET-8-trusted-integrated-calculation' -and $item.status -ceq 'TRUSTED_INTEGRATED_EVALUATOR_PASS' -and
            $item.containerRemoved -eq $true -and $item.generatedSourceExecuted -eq $false -and $item.generatedCodeExecutionEnabled -eq $false)
    } catch { return $false }
}
if (!$TrustedReceiptName) {
    $candidate = Get-ChildItem -LiteralPath $receiptRoot -File -Filter 'windows-static-web-*.json' |
        Where-Object { IsTrustedReceipt $_ } | Sort-Object LastWriteTimeUtc,Name -Descending | Select-Object -First 1
    if (!$candidate) { throw 'No historical trusted integrated evaluator receipt found. No inference or native planning started.' }
    $TrustedReceiptName = $candidate.Name
}
$receipt = Get-Item -LiteralPath (Join-Path $receiptRoot $TrustedReceiptName)
if (!(IsTrustedReceipt $receipt)) { throw 'Selected receipt is not a trusted integrated evaluator candidate' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Evidence must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$report = Join-Path $out 'candidate-preparation.json'
$values = @{
    CA_V8_ACTUAL_CANDIDATE_PREPARATION = '1'
    CA_V8_REPLACEMENT_COHORT = '1'
    CA_V8_REPLACEMENT_RESUME_REPORT = $ResumeReport
    CODINGASSISTANT_TEST_PILOT_RECEIPTS = $ReceiptNames
    CA_V8_REPO = $root
    CA_V8_REPORT = $report
    CA_V8_COMMIT = $ExpectedCommit
    CA_V8_NODE = $node
    CA_V8_NODE_SHA256 = (Get-FileHash -LiteralPath $node -Algorithm SHA256).Hash.ToLowerInvariant()
    CA_V8_DOCKER = $docker
    CA_V8_DOCKER_SHA256 = (Get-FileHash -LiteralPath $docker -Algorithm SHA256).Hash.ToLowerInvariant()
    CA_V8_RECEIPT_NAME = $TrustedReceiptName
    CA_V8_RECEIPT_SHA256 = (Get-FileHash -LiteralPath $receipt.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
}
$previous = @{}
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Write-Host "Actual local Software Engineer source generation; no generated execution."
Write-Host "Evidence directory: $out"
Push-Location $v2
try {
    & $node (Join-Path $root 'tests/m4/test_m4_v2_candidate_source_preflight.mjs')
    if ($LASTEXITCODE -ne 0) { throw 'Source preflight controls failed' }
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx 2>&1 |
        Tee-Object -FilePath (Join-Path $out 'build.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    & dotnet.exe test --solution CodingAssistant.slnx --no-build --no-progress --no-ansi |
        Tee-Object -FilePath (Join-Path $out 'backend.txt')
    if ($LASTEXITCODE -ne 0) { throw 'Backend regression failed' }
    & dotnet.exe ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --no-build
    if ($LASTEXITCODE -ne 0) { throw 'EF consistency failed' }
    foreach ($key in $values.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$values[$key],'Process')
    }
    $stdout = Join-Path $out 'actual.stdout.txt'
    $stderr = Join-Path $out 'actual.stderr.txt'
    $testArgs = @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',
        'Actual_local_engineer_prepares_distinct_inert_qualification_candidates','--output','Detailed','--no-progress','--no-ansi')
    $p = Start-Process -FilePath dotnet.exe -ArgumentList $testArgs -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) {
            Write-Host "Source preparation elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s"
            if (Test-Path -LiteralPath $report) {
                try {
                    $status = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
                    Write-Host "Stage: $($status.stage) | completed candidates: $(@($status.candidates).Count)"
                } catch { Write-Host 'Report update in progress' }
            }
        }
        $exit = $p.ExitCode
    } finally { $p.Dispose() }
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Raw | Write-Host }
    if ($exit -ne 0) {
        foreach ($file in @($stdout,$stderr)) {
            Select-String -LiteralPath $file -Pattern 'Assert\.|Expected:|Actual:|failed .*Actual_local_engineer|ActualCandidatePreparationTests\.cs:line|Test run summary' -Context 1,3 |
                Select-Object -First 25 | Out-Host
        }
        throw "Actual source preparation failed: exit $exit"
    }
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual report missing' }
    $evidence = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($evidence.passed -ne $true -or $evidence.commit -cne $ExpectedCommit -or
        $evidence.classification -cne 'OWNER_LOCAL_ACTUAL_SOURCE_PREPARATION_NO_EXECUTION' -or
        $evidence.stage -cne 'Complete' -or $evidence.version -cne 'actual-calculation-journal-source-preparation-v1' -or
        $evidence.modelDigest -cnotmatch '^[a-f0-9]{64}$' -or $evidence.qaModelDigest -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.restartReadbackPassed -ne $true -or $evidence.fixturePlanning -ne $true -or
        $evidence.cohort -cne 'actual-calculation-journal-replacement-v1' -or
        $evidence.sourceBuildPreflightPassed -ne $true -or $evidence.originalEvidenceReadbackPassed -ne $true -or
        $evidence.actualInferenceRequested -ne $true -or $evidence.generatedSourceExecuted -ne $false -or
        $evidence.coverageApproved -ne $false -or $evidence.executionPlanPrepared -ne $false -or
        $evidence.actualConsentSupplied -ne $false -or $evidence.executionEnabled -ne $false -or
        $evidence.runtimeQualified -ne $false -or $evidence.productAccepted -ne $false -or
        @($evidence.candidates).Count -ne 2) { throw 'Incomplete source preparation evidence' }
    $expected = @{
        'positive' = 'ChecksPassedNotVerified'
        'negative-history-persistence' = 'TestsFailed'
    }
    $seen = @{}
    foreach ($c in $evidence.candidates) {
        if (!$expected.ContainsKey($c.scenario) -or $seen.ContainsKey($c.scenario) -or
            $c.expectedOutcome -cne $expected[$c.scenario] -or $c.sourceReceiptCount -ne 2 -or
            $c.projectId -cnotmatch '^[a-f0-9]{32}$' -or $c.runId -cnotmatch '^[a-f0-9]{32}$' -or
            $c.sourceSha256 -cnotmatch '^[a-f0-9]{64}$' -or $c.lineageSha256 -cnotmatch '^[a-f0-9]{64}$' -or
            $c.archiveSha256 -cnotmatch '^[a-f0-9]{64}$' -or $c.mappingApprovalSha256 -cnotmatch '^[a-f0-9]{64}$' -or
            $c.packageSha256 -cnotmatch '^[a-f0-9]{64}$' -or $c.reviewFileSha256 -cnotmatch '^[a-f0-9]{64}$' -or
            $c.reviewFile -cne ($c.scenario + '.review.json')) { throw 'Invalid candidate review summary' }
        $seen[$c.scenario] = $true
        $path = Join-Path (Join-Path $out 'private-candidates') $c.reviewFile
        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $c.reviewFileSha256) {
            throw 'Candidate review package hash mismatch'
        }
        & $node (Join-Path $root 'tools/m4/v2_candidate_source_preflight.mjs') $path $c.reviewFileSha256 $c.sourceSha256
        if ($LASTEXITCODE -ne 0) { throw 'Candidate static build preflight failed; retain inert source evidence' }
    }
    foreach ($field in @('projectId','runId','sourceSha256','archiveSha256','mappingApprovalSha256')) {
        if (@($evidence.candidates | ForEach-Object { $_.$field } | Select-Object -Unique).Count -ne 2) {
            throw "Candidate identities are not distinct: $field"
        }
    }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_local_engineer_prepares_distinct_inert_qualification_candidates\s+\(' -Quiet)) {
        throw 'Missing explicit source preparation test pass'
    }
    if (Test-Path -LiteralPath (Join-Path $journal 'active')) { throw 'Active journal appeared' }
    Guard
    Write-Host 'V8_REPLACEMENT_CANDIDATE_PREPARATION_PASS' -ForegroundColor Green
    Write-Host 'Review the private JSON packages as text only. Do not open generated source in a browser.'
} catch {
    Write-Host 'V8_ACTUAL_CANDIDATE_PREPARATION_FAIL' -ForegroundColor Red
    if (Test-Path -LiteralPath $report) {
        Get-Content -LiteralPath $report -Raw | ConvertFrom-Json |
            Select-Object commit,passed,stage,failureType,failureCode,lastJobState,lastJobError,lastScopeBlockers,lastSourcePreflightFindings,resumedSourceRun,resumedSourceRevalidated,failureSourceFrames,elapsedMs |
            Format-List | Out-Host
    }
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
