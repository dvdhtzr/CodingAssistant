# Model-free validation of the new opt-in source contract, plus read-only inventory.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$branch = 'feature/v8-actual-candidate-qualification'
function Git([string[]]$Arguments) {
    $result = & git.exe -C $root @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $Arguments" }
    $result
}
function Guard {
    if ((Git @('remote','get-url','origin')) -notmatch '^(https://github\.com/|git@github\.com:|ssh://git@github\.com/)dvdhtzr/CodingAssistant(?:\.git)?/?$' -or
        (Git @('branch','--show-current')) -cne $branch -or (Git @('rev-parse','HEAD')) -cne $ExpectedCommit -or
        (Git @('status','--porcelain','--untracked-files=all'))) { throw 'Expected clean qualification branch/commit required' }
}
Guard
if (@(Get-ChildItem Env: | Where-Object { $_.Name -match '^CA_' -and $_.Value -eq '1' }).Count -ne 0 -or
    (Test-Path Env:CA_BEHAVIORAL_DRIVER_PINS_JSON)) { throw 'Clear existing qualification opt-ins first' }
$evidence = Join-Path $env:LOCALAPPDATA 'CodingAssistant-V8-ActualCandidatePreparation\dd64fd6ff9d1-1febc8a880ab473cb348f6834c63896f'
$report = Join-Path $evidence 'candidate-preparation.json'
$data = Get-Content -LiteralPath $report -Raw | ConvertFrom-Json
if ($data.commit -cne 'dd64fd6ff9d19d426d2213bf01a15800370ba062' -or $data.passed -ne $false -or
    $data.stage -cne 'positive:GenerationBudgetCheck' -or $data.resumedSourceRevalidated -ne $true -or
    $data.generatedSourceExecuted -ne $false -or $data.actualConsentSupplied -ne $false -or
    @($data.preflightRejectedGenerations).Count -ne 3) { throw 'Exact exhausted cohort report required' }
$workspace = Join-Path $evidence 'private-candidates'
Write-Host "Repository: $root | Branch: $branch | Commit: $ExpectedCommit"
Write-Host '=== RETAINED REJECTED GENERATIONS (source is inert JSON text only) ==='
$inventory = @()
foreach ($generation in 1..3) {
    $rows = @($data.preflightRejectedGenerations | Where-Object { $_.scenario -ceq 'positive' -and $_.generation -eq $generation })
    if ($rows.Count -ne 1) { throw "Missing or duplicate generation $generation" }
    $row = $rows[0]
    if ($row.reviewFile -cnotmatch "^positive\.generation-$generation\.(review|scope-rejected)\.json$") { throw 'Unexpected package name' }
    $file = Join-Path $workspace $row.reviewFile
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant() -cne $row.reviewFileSha256) { throw 'Package hash mismatch' }
    $pkg = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    if ($pkg.projectId -cne $row.projectId -or $pkg.runId -cne $row.runId) { throw 'Package identity mismatch' }
    $paths = @($pkg.sourceFiles | ForEach-Object { $_.path })
    $links = @()
    foreach ($html in @($pkg.sourceFiles | Where-Object { $_.path -cmatch '\.html$' })) {
        $markup = [regex]::Replace($html.content,'<!--[\s\S]*?-->','')
        foreach ($tag in [regex]::Matches($markup,'(?i)<(?:script|link)\b[^<>]*>')) {
            $match = [regex]::Match($tag.Value,'(?i)\b(?:src|href)\s*=\s*["'']([^"'']+)["'']')
            if ($match.Success) {
                $reference = $match.Groups[1].Value
                $target = $reference -creplace '^(?:\./|/)',''
                $links += [pscustomobject]@{
                    html = $html.path
                    reference = $reference
                    exactRootPathPresent = $paths -ccontains $target
                }
            }
        }
    }
    $inventory += [pscustomobject]@{
        generation = $generation
        projectId = $row.projectId
        runId = $row.runId
        hints = $row.hints
        files = $paths
        literalLinks = $links
    }
}
$inventory | ConvertTo-Json -Depth 8 | Write-Host
Push-Location $PSScriptRoot
try {
    & dotnet.exe format CodingAssistant.slnx --verify-no-changes
    if ($LASTEXITCODE -ne 0) { throw 'Format failed' }
    & dotnet.exe build CodingAssistant.slnx
    if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
    & dotnet.exe test --solution CodingAssistant.slnx --no-build --no-progress --no-ansi
    if ($LASTEXITCODE -ne 0) { throw 'Backend regression failed' }
    & dotnet.exe ef migrations has-pending-model-changes --project src/CodingAssistant.Infrastructure --startup-project src/CodingAssistant.Infrastructure --no-build
    if ($LASTEXITCODE -ne 0) { throw 'EF consistency failed' }
    Guard
    Write-Host 'V8_TASK_LINKED_SOURCE_CONTRACT_PASS' -ForegroundColor Green
    Write-Host 'No model inference, candidate writes, execution or new qualification authority requested.'
} finally {
    Pop-Location
}
