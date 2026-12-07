# Owner-local native admission preparation; metadata only, no generated execution or actual inference.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidatePattern('^windows-static-web-[a-f0-9]{12}\.json$')][string]$TrustedReceiptName,
    [string]$ReceiptNames = $env:CODINGASSISTANT_TEST_PILOT_RECEIPTS,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-QualificationPreflight')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-qualification-adapter'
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
$report = Join-Path $out 'qualification-preflight.json'
$values = @{
    CA_V8_QUALIFICATION_PREFLIGHT = '1'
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
Write-Host "Scripted QA; actual metadata only | Selected receipt: $TrustedReceiptName"
Write-Host "Evidence directory: $out"
Push-Location $v2
try {
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    Write-Host 'Backend regression (model-free)'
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
        'Actual_pinned_native_admission_reuses_coverage_session_lease_and_remains_closed','--output','Detailed','--no-progress','--no-ansi')
    $p = Start-Process -FilePath dotnet.exe -ArgumentList $testArgs -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "Native admission qualification elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s" }
        $exit = $p.ExitCode
    } finally { $p.Dispose() }
    foreach ($file in @($stdout,$stderr)) {
        Get-Content -LiteralPath $file -Tail 35 | Write-Host
        if ($exit -ne 0) {
            Select-String -LiteralPath $file -Pattern 'Behavioral review .* criterion ordinal .* rejected', 'Ollama .* output rejected', 'Assert\.', 'Expected:', 'Actual:' | ForEach-Object { Write-Host $_.ToString() }
        }
    }
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Raw | Write-Host }
    if ($exit -ne 0) { throw "Actual qualification failed: exit $exit" }
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual report missing: skipped test cannot qualify' }
    $evidence = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($evidence.passed -ne $true -or $evidence.commit -cne $ExpectedCommit -or
        $evidence.stage -cne 'Complete' -or $evidence.classification -cne 'OWNER_LOCAL_QUALIFICATION_PREFLIGHT_NO_LAUNCH' -or
        $evidence.preflight.version -cne 'windows-static-web-generated-qualification-preflight-v1' -or
        $evidence.preflight.planSha256 -cnotmatch '^[a-f0-9]{64} -or $evidence.revokedMappingBlocked -ne $true -or
        $evidence.closedAuthorization -cne 'EVALUATION_RUNTIME_UNQUALIFIED' -or
        $evidence.authoritySha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.consentSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.transportSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.historicalBindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.historicalEvidenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.dispatchObligationCount -ne 0 -or $evidence.actualInferenceRequested -ne $false -or
        $evidence.executionEnabled -ne $false -or $evidence.runtimeQualified -ne $false -or
        $evidence.productAccepted -ne $false -or $evidence.generatedSourceExecuted -ne $false) {
        throw 'Incomplete or mismatched native admission evidence'
    }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_pinned_native_admission_reuses_coverage_session_lease_and_remains_closed\s+\(' -Quiet)) {
        throw 'Missing explicit native admission test pass'
    }
    if (Test-Path -LiteralPath (Join-Path $journal 'active')) { throw 'Active journal appeared; no qualification marker' }
    Guard
    Write-Host 'V8_QUALIFICATION_PREFLIGHT_PASS' -ForegroundColor Green
} catch {
    Write-Host 'V8_QUALIFICATION_PREFLIGHT_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
 -or
        $evidence.preflight.recoveryIdentitySha256 -cnotmatch '^[a-f0-9]{64} -or $evidence.revokedMappingBlocked -ne $true -or
        $evidence.closedAuthorization -cne 'EVALUATION_RUNTIME_UNQUALIFIED' -or
        $evidence.authoritySha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.consentSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.transportSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.historicalBindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.historicalEvidenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.dispatchObligationCount -ne 0 -or $evidence.actualInferenceRequested -ne $false -or
        $evidence.executionEnabled -ne $false -or $evidence.runtimeQualified -ne $false -or
        $evidence.productAccepted -ne $false -or $evidence.generatedSourceExecuted -ne $false) {
        throw 'Incomplete or mismatched native admission evidence'
    }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_pinned_native_admission_reuses_coverage_session_lease_and_remains_closed\s+\(' -Quiet)) {
        throw 'Missing explicit native admission test pass'
    }
    if (Test-Path -LiteralPath (Join-Path $journal 'active')) { throw 'Active journal appeared; no qualification marker' }
    Guard
    Write-Host 'V8_QUALIFICATION_PREFLIGHT_PASS' -ForegroundColor Green
} catch {
    Write-Host 'V8_QUALIFICATION_PREFLIGHT_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
 -or
        $evidence.preflight.hostBindingSha256 -cnotmatch '^[a-f0-9]{64} -or $evidence.revokedMappingBlocked -ne $true -or
        $evidence.closedAuthorization -cne 'EVALUATION_RUNTIME_UNQUALIFIED' -or
        $evidence.authoritySha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.consentSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.transportSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.historicalBindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.historicalEvidenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.dispatchObligationCount -ne 0 -or $evidence.actualInferenceRequested -ne $false -or
        $evidence.executionEnabled -ne $false -or $evidence.runtimeQualified -ne $false -or
        $evidence.productAccepted -ne $false -or $evidence.generatedSourceExecuted -ne $false) {
        throw 'Incomplete or mismatched native admission evidence'
    }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_pinned_native_admission_reuses_coverage_session_lease_and_remains_closed\s+\(' -Quiet)) {
        throw 'Missing explicit native admission test pass'
    }
    if (Test-Path -LiteralPath (Join-Path $journal 'active')) { throw 'Active journal appeared; no qualification marker' }
    Guard
    Write-Host 'V8_QUALIFICATION_PREFLIGHT_PASS' -ForegroundColor Green
} catch {
    Write-Host 'V8_QUALIFICATION_PREFLIGHT_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
 -or
        $evidence.preflight.adapterLaunchAvailable -ne $false -or $evidence.confirmationStillClosed -ne $true -or
        $evidence.admissionState -cne 'Revoked' -or $evidence.revokedMappingBlocked -ne $true -or
        $evidence.closedAuthorization -cne 'EVALUATION_RUNTIME_UNQUALIFIED' -or
        $evidence.authoritySha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.consentSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.transportSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.historicalBindingSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.historicalEvidenceSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.dispatchObligationCount -ne 0 -or $evidence.actualInferenceRequested -ne $false -or
        $evidence.executionEnabled -ne $false -or $evidence.runtimeQualified -ne $false -or
        $evidence.productAccepted -ne $false -or $evidence.generatedSourceExecuted -ne $false) {
        throw 'Incomplete or mismatched native admission evidence'
    }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_pinned_native_admission_reuses_coverage_session_lease_and_remains_closed\s+\(' -Quiet)) {
        throw 'Missing explicit native admission test pass'
    }
    if (Test-Path -LiteralPath (Join-Path $journal 'active')) { throw 'Active journal appeared; no qualification marker' }
    Guard
    Write-Host 'V8_QUALIFICATION_PREFLIGHT_PASS' -ForegroundColor Green
} catch {
    Write-Host 'V8_QUALIFICATION_PREFLIGHT_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
