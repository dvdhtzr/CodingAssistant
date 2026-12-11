# Consolidated owner-local AK3 integrated acceptance: model-free regression and explicitly authorized six-role local Ollama + MCP fixture.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$PlannerModel = 'qwen3.5:9b',
    [string]$CoderModel = 'qwen2.5-coder:14b',
    [string]$ReviewerModel = 'qwen3.5:9b',
    [string]$QaModel = 'qwen3.6:35b-a3b',
    [string]$EmbeddingModel = 'nomic-embed-text:v1.5',
    [switch]$AuthorizeActualLocalInference,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-AK3Acceptance')
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/ak3-integrated-agent-intelligence'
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
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ak3-acceptance-evidence.json') -Encoding UTF8 }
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
        $state.marker = 'AK3_MODEL_FREE_ONLY'
        SaveState
        Write-Host 'AK3_MODEL_FREE_ONLY: actual local inference was not authorized; AK3 remains open.' -ForegroundColor Yellow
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
    $report = Join-Path $out 'ak3-actual-local.json'
    $settings = @{
        CA_AK3_LIVE='1'; CA_AK3_COMMIT=$ExpectedCommit; CA_AK3_REPORT=$report;
        CA_AK3_PLANNER=$PlannerModel; CA_AK3_PLANNER_DIGEST=$pins[$PlannerModel];
        CA_AK3_CODER=$CoderModel; CA_AK3_CODER_DIGEST=$pins[$CoderModel];
        CA_AK3_REVIEWER=$ReviewerModel; CA_AK3_REVIEWER_DIGEST=$pins[$ReviewerModel];
        CA_AK3_QA=$QaModel; CA_AK3_QA_DIGEST=$pins[$QaModel];
        CA_AK3_EMBED_MODEL=$EmbeddingModel; CA_AK3_EMBED_DIGEST=$pins[$EmbeddingModel];
        CA_AK3_OLLAMA_VERSION=$version
    }
    foreach ($name in $settings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$settings[$name],'Process')
    }
    $state.actualInferenceRequested = $true
    SaveState
    RunStage 'actual-local-ak3' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter','Actual_local_six_role_knowledge_and_mcp_acceptance','--output','Detailed','--no-progress','--no-ansi')
    if (!(Test-Path -LiteralPath $report)) { throw 'Actual-local acceptance report absent (test not executed or incomplete)' }
    $actual = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
    if ($actual.passed -ne $true -or $actual.commit -cne $ExpectedCommit -or
        $actual.classification -cne 'ACTUAL_LOCAL_AK3_SIX_ROLE_SOURCE_ONLY' -or $actual.serverVersion -cne $version -or
        $actual.executionEnabled -ne $false -or $actual.generatedSourceExecuted -ne $false -or
        $actual.restartReadback -ne $true -or $actual.sourceRevocationDenied -ne $true -or $actual.replayDenied -ne $true -or
        $actual.projectId -cnotmatch '^[a-f0-9]{32}$' -or $actual.runId -cnotmatch '^[a-f0-9]{32}$' -or
        $actual.sourceHash -cnotmatch '^[a-f0-9]{64}$') { throw 'Actual AK3 acceptance report mismatch' }
    $roles = @('ProductOwner','SolutionArchitect','TechnicalLead','SoftwareEngineer','LeadSoftwareEngineer','QaEngineer')
    if (@($actual.roles).Count -ne 6 -or @($roles | Where-Object { $_ -cnotin $actual.roles }).Count -ne 0) {
        throw 'Missing actual role evidence'
    }
    foreach ($pin in $pins.GetEnumerator()) {
        if ($actual.pins.PSObject.Properties[$pin.Key].Value -cne $pin.Value) { throw "Model pin mismatch: $($pin.Key)" }
    }
    $receipts = @($actual.receiptEvidence)
    foreach ($role in $roles) {
        if (@($receipts | Where-Object { $_.role -ceq $role -and $_.receipt.LeaseId -cmatch '^[a-f0-9]{32}
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AK3_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AK3_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -and
            $_.receipt.QueryLeaseId -cmatch '^[a-f0-9]{32}
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AK3_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AK3_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -and $_.receipt.ResponseSha256 -cmatch '^[a-f0-9]{64}
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AK3_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AK3_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 -and
            $_.payloadSha256 -cmatch '^[a-f0-9]{64}
    if ($mcp.projectId -cne $actual.projectId -or $mcp.actualFactMatched -ne $true -or $mcp.revocationConfirmed -ne $true -or
        $mcp.crossProjectDenied -ne $true -or $mcp.replayDenied -ne $true -or $mcp.acceptedLeases -ne 2 -or
        $mcp.metadataEvents -ne 6 -or $mcp.selectionLeaseId -ceq $mcp.continuationLeaseId) { throw 'Same-project MCP qualification missing' }
    foreach ($field in @('approvalSha256','invocationSha256','selectionSha256','argumentSha256','resultSha256','continuationSha256')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{64}$') { throw "Missing or invalid MCP receipt hash: $field" }
    }
    foreach ($field in @('grantId','selectionLeaseId','continuationLeaseId')) {
        if ($mcp.$field -cnotmatch '^[a-f0-9]{32}$') { throw "Missing or invalid MCP receipt ID: $field" }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AK3_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AK3_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
 }).Count -lt 1) { throw "Missing pinned role receipt: $role" }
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
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AK3_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AK3_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
