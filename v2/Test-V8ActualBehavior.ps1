# Revised versioned coverage qualification. Original all-Addressed test is retired, not a pass.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [ValidatePattern('^windows-static-web-[a-f0-9]{12}\.json$')][string]$TrustedReceiptName,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ActualCoverage')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v8-operational-acceptance'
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
$report = Join-Path $out 'actual-coverage.json'
$values = @{
    CA_V8_ACTUAL_COVERAGE = '1'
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
Write-Host "QA model: qwen3.6:35b-a3b | Selected receipt: $TrustedReceiptName"
Write-Host "Evidence directory: $out"
Push-Location $v2
try {
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    foreach ($key in $values.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$values[$key],'Process')
    }
    $stdout = Join-Path $out 'actual.stdout.txt'
    $stderr = Join-Path $out 'actual.stderr.txt'
    $args = @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',
        'Actual_QA_and_pinned_binder_qualify_versioned_coverage_without_execution','--output','Detailed','--no-progress','--no-ansi')
    $p = Start-Process -FilePath dotnet.exe -ArgumentList $args -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "Actual semantic/binder qualification elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s" }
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
        $evidence.stage -cne 'Complete' -or $evidence.model -cne 'qwen3.6:35b-a3b' -or
        $evidence.authority.version -cne 'behavioral-coverage-authority-v1' -or
        $evidence.authority.authoritySha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $evidence.native.coverageAuthoritySha256 -cne $evidence.authority.authoritySha256 -or
        $evidence.positiveResolved.state -cne 'AdvisoryResolved' -or
        @($evidence.positiveOriginal.criteria).Count -ne 7 -or
        @($evidence.positiveResolved.criteria).Count -ne 7 -or
        $evidence.negative.staticRejected -ne $true -or $evidence.negative.authorityRejected -ne $true -or
        $evidence.diagnosticCount -ne 14 -or @($evidence.observations).Count -ne 14 -or
        $evidence.modelDigest -cnotmatch '^[a-f0-9]{64}
        @($evidence.observations | Where-Object { $_.staticStatus -ceq 'ExactSequenceMatch' }).Count -ne 10 -or
        @($evidence.observations | Where-Object { $_.staticStatus -in @('SequenceMismatch','UnsupportedOrMissing') }).Count -ne 4 -or
        $evidence.native.revokedMappingBlocked -ne $true -or
        $evidence.executionEnabled -ne $false -or $evidence.runtimeQualified -ne $false -or $evidence.productAccepted -ne $false -or
        $evidence.native.generatedSourceExecuted -ne $false) { throw 'Incomplete or mismatched revised actual qualification evidence' }
    if (!(Select-String -LiteralPath $stdout -Pattern '^\s*passed .*\.Actual_QA_and_pinned_binder_qualify_versioned_coverage_without_execution\s+\(' -Quiet)) {
        throw 'Missing explicit integrated actual test pass'
    }
    Guard
    Write-Host 'V8_ACTUAL_COVERAGE_PASS' -ForegroundColor Green
} catch {
    Write-Host 'V8_ACTUAL_COVERAGE_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
 -or
        @($evidence.observations | Select-Object -ExpandProperty criterionId -Unique).Count -ne 14 -or
        @($evidence.observations | Select-Object -ExpandProperty leaseId -Unique).Count -ne 14 -or
        @($evidence.observations | Where-Object { $_.modelDigest -cne $evidence.modelDigest -or
            $_.leaseId -cnotmatch '^[a-f0-9]{32}
        @($evidence.observations | Where-Object { $_.staticStatus -ceq 'ExactSequenceMatch' }).Count -ne 10 -or
        @($evidence.observations | Where-Object { $_.staticStatus -in @('SequenceMismatch','UnsupportedOrMissing') }).Count -ne 4 -or
        $evidence.native.revokedMappingBlocked -ne $true -or
        $evidence.executionEnabled -ne $false -or $evidence.runtimeQualified -ne $false -or $evidence.productAccepted -ne $false -or
        $evidence.native.generatedSourceExecuted -ne $false) { throw 'Incomplete or mismatched revised actual qualification evidence' }
    Guard
    Write-Host 'V8_ACTUAL_COVERAGE_PASS' -ForegroundColor Green
} catch {
    Write-Host 'V8_ACTUAL_COVERAGE_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
 -or $_.responseSha256 -cnotmatch '^[a-f0-9]{64}
        @($evidence.observations | Where-Object { $_.staticStatus -ceq 'ExactSequenceMatch' }).Count -ne 10 -or
        @($evidence.observations | Where-Object { $_.staticStatus -in @('SequenceMismatch','UnsupportedOrMissing') }).Count -ne 4 -or
        $evidence.native.revokedMappingBlocked -ne $true -or
        $evidence.executionEnabled -ne $false -or $evidence.runtimeQualified -ne $false -or $evidence.productAccepted -ne $false -or
        $evidence.native.generatedSourceExecuted -ne $false) { throw 'Incomplete or mismatched revised actual qualification evidence' }
    Guard
    Write-Host 'V8_ACTUAL_COVERAGE_PASS' -ForegroundColor Green
} catch {
    Write-Host 'V8_ACTUAL_COVERAGE_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
 -or
            $_.verdict -cnotin @('Addressed','NotAddressed','UnableToDetermine') -or
            [string]::IsNullOrWhiteSpace($_.criterionText) }).Count -ne 0 -or
        @($evidence.observations | Where-Object { $_.staticStatus -ceq 'ExactSequenceMatch' }).Count -ne 10 -or
        @($evidence.observations | Where-Object { $_.staticStatus -in @('SequenceMismatch','UnsupportedOrMissing') }).Count -ne 4 -or
        $evidence.native.revokedMappingBlocked -ne $true -or
        $evidence.executionEnabled -ne $false -or $evidence.runtimeQualified -ne $false -or $evidence.productAccepted -ne $false -or
        $evidence.native.generatedSourceExecuted -ne $false) { throw 'Incomplete or mismatched revised actual qualification evidence' }
    Guard
    Write-Host 'V8_ACTUAL_COVERAGE_PASS' -ForegroundColor Green
} catch {
    Write-Host 'V8_ACTUAL_COVERAGE_FAIL' -ForegroundColor Red
    throw
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
