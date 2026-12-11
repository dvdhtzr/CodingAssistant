# Consolidated owner-local AK2 feature acceptance: model-free regression + explicitly authorized local Ollama fixture.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$FixtureModel = 'qwen3.5:9b',
    [switch]$AuthorizeActualLocalInference,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AK2Acceptance')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/ak2-agent-capabilities'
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
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$true; executionEnabled=$false; pins=$null; actualReport=$null}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ak2-acceptance-evidence.json') -Encoding UTF8 }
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
$prior = @{}
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Origin: $(Git @('remote','get-url','origin'))"
Write-Host "Evidence directory: $out"
SaveState
try {
    $env:MSBUILDDISABLENODEREUSE = '1'
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    RunStage 'backend' @('test','--solution','CodingAssistant.slnx','--no-build','--output','Detailed','--no-progress','--no-ansi')
    RunStage 'ef' @('ef','migrations','has-pending-model-changes','--project','src\CodingAssistant.Infrastructure','--startup-project','src\CodingAssistant.Infrastructure','--no-build')
    $web = Join-Path $v2 'src\CodingAssistant.Web'
    $node = (Get-Command node.exe -ErrorAction Stop).Source
    $npm = (Get-Command npm.cmd -ErrorAction Stop).Source
    $npmCli = Join-Path (Split-Path -Parent $npm) 'node_modules\npm\bin\npm-cli.js'
    if (!(Test-Path -LiteralPath $npmCli)) { throw "npm CLI not found: $npmCli" }
    $quotedCli = '"' + $npmCli + '"'
    RunStage 'frontend-install' @($quotedCli,'ci','--no-audit','--no-fund') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard

    if (!$AuthorizeActualLocalInference) {
        $state.status = 'ModelFreePassedActualNotAuthorized'
        $state.marker = 'AK2_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AK2_MODEL_FREE_ONLY: actual local inference was not authorized; AK2 remains open.' -ForegroundColor Yellow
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
    $digest = Pin $FixtureModel
    if ($version -notmatch '^\d+\.\d+\.\d+(?:[-+][A-Za-z0-9.-]+)?$') { throw 'Ollama server version not observed' }
    $state.pins = [ordered]@{model=$FixtureModel; digest=$digest; ollamaVersion=$version}
    $state.pins | Format-List | Out-Host
    $report = Join-Path $out 'ak2-actual-local.json'
    $settings = @{
        CA_AK2_LIVE='1'; CA_AK2_COMMIT=$ExpectedCommit; CA_AK2_REPORT=$report;
        CA_AK2_MODEL=$FixtureModel; CA_AK2_DIGEST=$digest; CA_AK2_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ak2' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_mcp_selection_and_continuation_acceptance','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.model -cne $FixtureModel -or $actual.digest -cne $digest -or $actual.version -cne $version -or
        $actual.classification -cne 'ACTUAL_LOCAL_MCP_STRUCTURED_SELECTION_AND_CONTINUATION' -or
        $actual.protocol -cne '2025-11-25' -or $actual.schemaSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.evidence.actualFactMatched -ne $true -or $actual.evidence.revocationConfirmed -ne $true -or
        $actual.evidence.crossProjectDenied -ne $true -or $actual.evidence.replayDenied -ne $true -or
        $actual.evidence.acceptedLeases -ne 2 -or $actual.evidence.metadataEvents -ne 6) { throw 'Actual AK2 acceptance report mismatch' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($actual.evidence.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid receipt hash: $field" }
    }
    foreach ($field in @('projectId','grantId','selectionLeaseId','continuationLeaseId')) {
        if ($actual.evidence.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid receipt ID: $field" }
    }
    if ($actual.evidence.selectionLeaseId -ceq $actual.evidence.continuationLeaseId) { throw 'Distinct provider receipts required' }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AK2_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AK2_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
