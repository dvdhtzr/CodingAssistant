# Consolidated AO5 owner-local validation. No actual inference, generated code execution, or cloud.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AO5Acceptance')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/ao5-workflow-explorer'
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
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows required' }
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant'
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) { throw 'Use consolidated checkout' }
$gitRoot = (Git @('rev-parse','--show-toplevel')).Replace('/','\')
if ([IO.Path]::GetFullPath($gitRoot) -ine [IO.Path]::GetFullPath($root)) { throw 'Git root mismatch' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' })
if ($optIns.Count -gt 0) { throw "Unset explicit CA_ qualification flags: $($optIns.Name -join ', ')" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Evidence must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; generatedSourceExecuted=$false; executionEnabled=$false; ao4AcceptedCommit='d9ee6d47af32d5537d53a951c4d9e36a84076f02'; schemaChange=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ao5-acceptance-evidence.json') -Encoding UTF8 }
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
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
        foreach ($file in @($stdout,$stderr)) {
            if (Test-Path -LiteralPath $file -PathType Leaf) {
                if ($file -eq $stdout) { $row.stdoutSha256 = Hash $file } else { $row.stderrSha256 = Hash $file }
                Get-Content -LiteralPath $file -Tail 25 | Write-Host
                if ($row.exitCode -ne 0) {
                    Select-String -LiteralPath $file -Pattern '^\s*failed ', 'Assert\.', 'error [A-Z]+[0-9]+:', 'error WHITESPACE:', 'Exception:' -Context 0,6 |
                        Select-Object -First 20 | ForEach-Object { Write-Host $_.ToString() }
                }
            }
        }
        SaveState
        Write-Host "$Name elapsed $($row.seconds)s | exit $($row.exitCode)"
    }
}
$prior = @{}
function SetQualification([hashtable]$Settings) {
    foreach ($name in $Settings.Keys) {
        if (!$prior.ContainsKey($name)) { $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process') }
        [Environment]::SetEnvironmentVariable($name,[string]$Settings[$name],'Process')
    }
}
function ClearQualification([string[]]$Names) {
    foreach ($name in $Names) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
}
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Evidence directory: $out"
SaveState
try {
    SetQualification @{MSBUILDDISABLENODEREUSE='1'}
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
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @('--test','--test-concurrency=1','tests/browser.test.mjs','tests/coordination.browser.test.mjs','tests/knowledge.browser.test.mjs','tests/mcp.browser.test.mjs') $node $web
    Guard
    $browserReport = Join-Path $out 'ao5-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport; CA_AO4_BROWSER_QUALIFY='1'}
    SetQualification $browserSettings
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally { ClearQualification @($browserSettings.Keys) }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Real Host/browser budget report missing or failed' }
    $state.browserReport = $browserReport
    $state.browserReportSha256 = Hash $browserReport
    SaveState
    $workflowReport = Join-Path $out 'ao5-workflow-browser.json'
    $workflowSettings = @{CA_AO5_QUALIFY='1'; CA_AO5_WEB=$web; CA_AO5_NODE=$node; CA_AO5_REPORT=$workflowReport}
    SetQualification $workflowSettings
    try {
        RunStage 'real-host-workflow' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.Ao5WorkflowBrowserAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally { ClearQualification @($workflowSettings.Keys) }
    if (!(Test-Path -LiteralPath $workflowReport)) { throw 'AO5 workflow browser report missing' }
    $expected = Join-Path $out 'ao5-expected-evidence.json'
    if (!(Test-Path -LiteralPath $expected)) { throw 'AO5 expected persisted evidence missing' }
    $workflow = Get-Content -LiteralPath $workflowReport -Raw | ConvertFrom-Json
    $db = Get-Content -LiteralPath $expected -Raw | ConvertFrom-Json
    if ($workflow.passed -ne $true -or $workflow.classification -cne 'MODEL_FREE_REAL_HOST_AO5_WORKFLOW' -or
        $workflow.executionEnabled -ne $false -or $workflow.generatedSourceExecuted -ne $false -or
        $workflow.projectIsolation -ne $true -or $workflow.keyboard -ne $true -or $workflow.reducedMotion -ne $true -or
        $workflow.layoutPersisted -ne $true -or $workflow.boundedWindow -ne $true -or $workflow.noMutationRequests -ne $true -or
        @($workflow.interactions.samples).Count -ne 20 -or $null -eq $workflow.interactions.p95Ms -or $workflow.interactions.p95Ms -gt 500 -or
        $null -eq $workflow.first100Ms -or $workflow.first100Ms -gt 2000 -or @($workflow.handoffs).Count -lt 3 -or
        ($workflow.handoffs -join ',') -cne (($db.handoffs | ForEach-Object { $_.sequence }) -join ',') -or
        @($workflow.retries).Count -lt 4 -or ($workflow.retries.sequence -join ',') -cne ($db.retry.sequence -join ',') -or
        'InvocationStopped' -cnotin $workflow.retries.stage -or 'CorrectionAppended' -cnotin $workflow.retries.stage -or
        'ValidationRejected' -cnotin $workflow.retries.stage -or $workflow.renderedEdges -lt @($workflow.handoffs).Count) { throw 'AO5 workflow evidence failed or incomplete' }
    $state.workflowReport = $workflowReport
    $state.workflowReportSha256 = Hash $workflowReport
    $state.expectedEvidence = $expected
    $state.expectedEvidenceSha256 = Hash $expected
    Guard
    Git @('fetch','origin',$branch) | Out-Host
    if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch changed during validation' }
    Guard
    $state.status = 'ValidationPassedAcceptancePending'
    $state.marker = 'AO5_VALIDATION_PASS_PENDING_ACCEPTANCE'
    $state.acceptanceRemaining = @('Independent review of real persisted handoff and retry identity evidence, browser measurements, and source-defined regression coverage','Explicit owner disposition and merge authorization')
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO5_VALIDATION_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    Write-Host "Evidence directory: $out"
}
