# Local-only synthetic semantic diagnostic. Not a qualification or approval gate.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][switch]$CaptureFixtureRationales,
    [ValidateSet('qwen3.6:35b-a3b','qwen3.5:9b','qwen2.5-coder:14b')][string]$DiagnosticModel = 'qwen3.6:35b-a3b'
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
if (!$CaptureFixtureRationales) { throw 'Explicit synthetic-fixture rationale capture required' }
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
if ([IO.Path]::GetFullPath($root) -ine (Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory')) { throw 'Wrong worktree' }
if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$') { throw 'Wrong origin' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' })
if ($optIns.Count -gt 0) { throw "Unset existing explicit CA_ opt-ins: $($optIns.Name -join ', ')" }
$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-SemanticDiagnostic') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$report = Join-Path $out 'semantic-diagnostic.json'
$values = @{
    CA_V8_SEMANTIC_DIAGNOSTIC = '1'
    CA_V8_SEMANTIC_MODEL = $DiagnosticModel
    CA_V8_SEMANTIC_REPORT = $report
    CA_V8_COMMIT = $ExpectedCommit
}
$previous = @{}
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Write-Host "Diagnostic model: $DiagnosticModel (no production roster change)"
Write-Host 'Only synthetic fixture criteria and final QA rationales are recorded. No protected project capture or qualification.'
Write-Host "Evidence directory: $out"
Push-Location $v2
try {
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Formatting failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    & dotnet.exe test --project tests/CodingAssistant.Host.Tests --no-build --filter Typed_assertion_projection_preserves_exact_actions_values_and_order --output Detailed --no-progress --no-ansi
    if ($LASTEXITCODE -ne 0) { throw 'Deterministic assertion projection failed' }
    Write-Host 'V8_ASSERTION_PROJECTION_PASS' -ForegroundColor Green
    foreach ($key in $values.Keys) {
        $previous[$key] = [Environment]::GetEnvironmentVariable($key,'Process')
        [Environment]::SetEnvironmentVariable($key,$values[$key],'Process')
    }
    $stdout = Join-Path $out 'diagnostic.stdout.txt'
    $stderr = Join-Path $out 'diagnostic.stderr.txt'
    $arguments = @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',
        'Diagnose_fixed_QA_history_coverage_on_synthetic_fixtures','--output','Detailed','--no-progress','--no-ansi')
    $p = Start-Process -FilePath dotnet.exe -ArgumentList $arguments -WorkingDirectory $v2 -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $timer = [Diagnostics.Stopwatch]::StartNew()
    try {
        $handle = $p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "Semantic diagnostic elapsed $([Math]::Round($timer.Elapsed.TotalSeconds))s" }
        $exit = $p.ExitCode
    } finally { $p.Dispose() }
    foreach ($file in @($stdout,$stderr)) { Get-Content -LiteralPath $file -Tail 40 | Write-Host }
    if (Test-Path -LiteralPath $report) { Get-Content -LiteralPath $report -Raw | Write-Host }
    if ($exit -ne 0) { throw "Diagnostic test failed: exit $exit" }
    if (!(Test-Path -LiteralPath $report)) { throw 'Diagnostic report missing' }
    $evidence = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($evidence.completed -ne $true -or $evidence.commit -cne $ExpectedCommit -or
        $evidence.classification -cne 'SYNTHETIC_FIXTURE_DIAGNOSTIC_ONLY' -or
        $evidence.model -cne $DiagnosticModel -or $evidence.evidenceMode -cne 'TypedAssertionProjection' -or @($evidence.results).Count -ne 14 -or
        $evidence.executionEnabled -ne $false -or $evidence.qualificationPassed -ne $false) { throw 'Incomplete diagnostic evidence' }
    Guard
    $positive = @($evidence.results | Where-Object { $_.expectedVerdict -ceq 'Addressed' })
    $negative = @($evidence.results | Where-Object { $_.expectedVerdict -ceq 'NotAddressed' })
    $positiveCorrect = @($positive | Where-Object { $_.matchesExpected -eq $true }).Count
    $negativeCorrect = @($negative | Where-Object { $_.matchesExpected -eq $true }).Count
    Write-Host "Model: $DiagnosticModel | Positive: $positiveCorrect/$($positive.Count) | Negative: $negativeCorrect/$($negative.Count)"
    Write-Host 'V8_SEMANTIC_DIAGNOSTIC_COMPLETE (NOT qualification)' -ForegroundColor Cyan
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key,$previous[$key],'Process') }
    Pop-Location
    Write-Host "Evidence directory: $out"
}
