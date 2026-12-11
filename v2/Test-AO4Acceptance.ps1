# AO4 consolidated owner-local acceptance preparation. Not eligible to run until implementation coverage is complete.
# Reuses the accepted AK3 local pin/evidence pattern; no generated source execution or production activation.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$PlannerModel = 'qwen3.5:9b',
    [string]$CoderModel = 'qwen2.5-coder:14b',
    [string]$ReviewerModel = 'qwen3.5:9b',
    [string]$QaModel = 'qwen3.6:35b-a3b',
    [string]$EmbeddingModel = 'nomic-embed-text:v1.5',
    [switch]$AuthorizeActualLocalInference,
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
    if ((Git @('rev-parse','HEAD')) -cne $ExpectedCommit) { throw 'HEAD mismatch' }
    if ((Git @('branch','--show-current')) -cne $branch) { throw 'Branch mismatch' }
    if (Git @('status','--porcelain','--untracked-files=all')) { throw 'Dirty worktree' }
    if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?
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
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$false; executionEnabled=$false; pins=$null; actualReport=$null}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ao4-acceptance-evidence.json') -Encoding UTF8 }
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
# No owner override: these are mandatory implementation/evidence gaps in the approved AO4 plan.
# Remove only after the respective source, fixture and readback obligations are implemented.
$implementationBlockers = @(
    'Exhaustive registered operation/authority and terminal-path matrix, including recovery and observation saturation'
    'Exact ordinary repair recheck and remaining staged/delegated source-write and workflow handoff correlation'
    'Remaining semantic context selection and role-specific contract/policy/source inspection'
    'Complete six-role browser, retention, security and quantitative evidence (including comparable provider costs where applicable)'
)
if ($implementationBlockers.Count -gt 0) {
    $state.status = 'BlockedImplementationIncomplete'
    $state.marker = 'AO4_ACCEPTANCE_BLOCKED'
    $state.error = $implementationBlockers -join '; '
    SaveState
    Write-Host $state.marker -ForegroundColor Yellow
    throw $state.error
}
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
    RunStage 'frontend-audit-production' @($quotedCli,'audit','--omit=dev') $node $web
    RunStage 'frontend-audit' @($quotedCli,'audit') $node $web
    RunStage 'frontend-unit' @($quotedCli,'test') $node $web
    RunStage 'frontend-build' @($quotedCli,'run','build') $node $web
    RunStage 'frontend-browser' @($quotedCli,'run','test:browser') $node $web
    Guard

    # Reuse the real Host/browser budget fixture on the exact AO4 build.
    # This is not, by itself, complete six-role acceptance.
    $browserReport = Join-Path $out 'ao4-browser-budgets.json'
    $browserSettings = @{CA_AO1_QUALIFY='1'; CA_AO1_WEB=$web; CA_AO1_NODE=$node; CA_AO1_REPORT=$browserReport}
    foreach ($name in $browserSettings.Keys) {
        $prior[$name] = [Environment]::GetEnvironmentVariable($name,'Process')
        [Environment]::SetEnvironmentVariable($name,[string]$browserSettings[$name],'Process')
    }
    try {
        RunStage 'real-host-browser-budgets' @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter-class','CodingAssistant.Host.Tests.ObservatoryOwnerAcceptanceTests','--output','Detailed','--no-progress','--no-ansi')
    } finally {
        foreach ($name in $browserSettings.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    }
    if (!(Test-Path -LiteralPath $browserReport) -or (Get-Content -LiteralPath $browserReport -Raw | ConvertFrom-Json).passed -ne $true) { throw 'Actual Host/browser budget report absent or failed' }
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
    if ($paired.passed -ne $true -or $paired.pairs -ne 5 -or
        $paired.classification -cne 'MODEL_FREE_PAIRED_SIX_ROLE_HOST_WORKFLOWS' -or
        @($paired.offSamplesMs).Count -ne 5 -or @($paired.onSamplesMs).Count -ne 5 -or
        $paired.addedMs -gt [Math]::Max(100, $paired.offMedianMs * .05)) { throw 'Paired six-role overhead evidence failed or incomplete' }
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
            if ($leaseId -cnotmatch '^[a-f0-9]{32}
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    # Deliberately no success disposition until the full AO4 requirement-to-evidence
    # checks are implemented, rather than treating stage exit codes as milestone proof.
    throw 'Full AO4 requirement-to-evidence disposition is not implemented'
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Wrong origin' }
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
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$false; executionEnabled=$false; pins=$null; actualReport=$null}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ao4-acceptance-evidence.json') -Encoding UTF8 }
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
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AO4_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Invalid provider lease link' }
            $links = @($observations | Where-Object { $_.actor -ceq $role -and $_.ReferenceId -ceq $row.ReferenceId -and $_.payload.round -eq $row.payload.round -and $_.payload.stage -ceq 'LeaseLinked' -and $_.payload.leaseId -ceq $leaseId -and $_.Sequence -lt $row.Sequence })
            if ($links.Count -ne 1) { throw 'Provider observation has no exact preceding round lease link' }
        }
    }
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AO4_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
) { throw 'Wrong origin' }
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
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$false; executionEnabled=$false; pins=$null; actualReport=$null}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'ao4-acceptance-evidence.json') -Encoding UTF8 }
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
    $state.actualReport = $report
    $state.actualReportSha256 = (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash.ToLowerInvariant()
    Guard
    $state.status = 'Passed'
    $state.marker = 'AO4_ACCEPTANCE_PASS'
    SaveState
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.marker = 'AO4_ACCEPTANCE_FAIL'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host $state.marker -ForegroundColor Red
    throw
} finally {
    foreach ($name in $prior.Keys) { [Environment]::SetEnvironmentVariable($name,$prior[$name],'Process') }
    [Environment]::SetEnvironmentVariable('MSBUILDDISABLENODEREUSE',$oldReuse,'Process')
    Write-Host "Evidence directory: $out"
}
