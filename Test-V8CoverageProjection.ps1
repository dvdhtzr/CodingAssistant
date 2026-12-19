# Focused model-free validation of production typed behavioral evidence; no authority or execution qualification.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [string]$OutputDirectory = (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-CoverageProjection')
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
# Do not inherit explicit owner-host qualification opt-ins from another terminal workflow.
$optIns = @(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' })
if ($optIns.Count -gt 0) { throw "Unset explicit CA_ opt-in flags before model-free validation: $($optIns.Name -join ', ')" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $OutputDirectory -ieq $root) { throw 'Evidence must be outside repository' }
$out = Join-Path $OutputDirectory ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $out -Force | Out-Null
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; repository=$root; status='Running'; marker=$null; error=$null; stages=@(); actualInferenceRequested=$false; schemaChange=$false; executionEnabled=$false}
function SaveState { $state | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath (Join-Path $out 'coverage-projection-evidence.json') -Encoding UTF8 }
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
Write-Host "Repository: $root | branch: $branch | commit: $ExpectedCommit"
Write-Host "Evidence directory: $out"
SaveState
try {
    RunStage 'format' @('format','CodingAssistant.slnx','--verify-no-changes')
    RunStage 'build' @('build','CodingAssistant.slnx')
    $tests = @(
        'Production_assertion_projection_pins_every_operation_and_driver_requirement',
        'Typed_coverage_preview_is_exact_project_scoped_read_only_and_never_authorizes',
        'Even_exact_sequences_cannot_approve_an_unrelated_prose_requirement'
    )
    foreach ($test in $tests) {
        RunStage $test @('test','--project','tests/CodingAssistant.Host.Tests','--no-build','--filter',$test,'--output','Detailed','--no-progress','--no-ansi')
        if (!(Select-String -LiteralPath (Join-Path $out ($test+'.stdout.txt')) -Pattern ('^\s*passed .*\.'+[regex]::Escape($test)+'\s+\(') -Quiet)) {
            throw "Missing explicit test pass: $test"
        }
    }
    # Read-only inventory for the next driver-capability design. This is not receipt
    # validation, current Docker observation, host provenance or runtime authority.
    $receiptRoot = Join-Path $env:LOCALAPPDATA 'CodingAssistant\qualifications'
    $inventory = @()
    if (Test-Path -LiteralPath $receiptRoot -PathType Container) {
        foreach ($file in @(Get-ChildItem -LiteralPath $receiptRoot -File -Filter 'windows-static-web-*.json' |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 20)) {
            if ($file.Name -notmatch '^windows-static-web-[a-f0-9]{12}\.json$' -or
                $file.Length -gt 65536 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { continue }
            try {
                $receipt = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
                if ($receipt.stage -cne 'AET-8-trusted-integrated-calculation') { continue }
                $inventory += [ordered]@{
                    name=$file.Name; rawSha256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
                    status=$receipt.status; evaluatorSha256=$receipt.evaluatorSha256; driverSha256=$receipt.driverSha256
                    containerRemoved=$receipt.containerRemoved; generatedSourceExecuted=$receipt.generatedSourceExecuted
                    workingRestart=$receipt.observations.working.history_survives_browser_restart
                    brokenRestart=$receipt.observations.broken.history_survives_browser_restart
                    spoofRestart=$receipt.observations.spoof.history_survives_browser_restart
                }
            } catch { Write-Host "Skipped unreadable historical receipt: $($file.Name)" }
        }
    }
    $state['historicalReceiptInventory'] = $inventory
    $state['driverQualified'] = $false
    $state['coverageAuthorized'] = $false
    Guard
    $state.status = 'Passed'
    $state.marker = 'V8_COVERAGE_PROJECTION_PASS'
    SaveState
    Get-Content -LiteralPath (Join-Path $out 'coverage-projection-evidence.json') -Raw | Write-Host
    Write-Host $state.marker -ForegroundColor Green
} catch {
    $state.status = 'Failed'
    $state.error = $_.Exception.Message
    SaveState
    Write-Host 'V8_COVERAGE_PROJECTION_FAIL' -ForegroundColor Red
    throw
} finally {
    Write-Host "Evidence directory: $out"
}
