# V9 integrated product frontend checkpoint; retained Host contracts and fixtures, not final acceptance.
# No generated-source execution, production activation, Ollama calls, or cloud inference.
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedCommit,
    [Parameter(Mandatory=$true)][string]$AdvancedEvidence
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$branch = 'feature/v9-product-frontend'
$web = Join-Path $v2 'src\CodingAssistant.Web'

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
if ([IO.Path]::GetFullPath((Git @('rev-parse','--show-toplevel')).Replace('/','\')) -ine [IO.Path]::GetFullPath($root)) { throw 'Git root mismatch' }
Guard
Git @('fetch','origin',$branch) | Out-Host
if ((Git @('rev-parse','FETCH_HEAD')) -cne $ExpectedCommit) { throw 'Remote branch mismatch' }
$unexpected = @(Get-ChildItem Env: | Where-Object {
    $_.Name -match '^CodingAssistant(__|:)' -or $_.Name -eq 'CA_V9_SCHEMA_OUTPUT' -or
    ($_.Name -match '^CA_' -and $_.Value -eq '1')
})
if ($unexpected.Count -gt 0) { throw "Unset explicit configuration/qualification overrides before isolated contract capture: $($unexpected.Name -join ', ')" }

$out = Join-Path (Join-Path $env:LOCALAPPDATA 'CodingAssistant-V9Integration') ($ExpectedCommit.Substring(0,12)+'-'+[Guid]::NewGuid().ToString('N'))
if ([IO.Path]::GetFullPath($out).StartsWith([IO.Path]::GetFullPath($root)+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Evidence must be outside repository' }
New-Item -ItemType Directory -Path $out | Out-Null
$statePath = Join-Path $out 'v9-integration-evidence.json'
$state = [ordered]@{commit=$ExpectedCommit; branch=$branch; status='Running'; marker=$null; error=$null; stages=@(); files=@(); actualInferenceRequested=$false; generatedSourceExecuted=$false; executionEnabled=$false; protectedCaptureEnabled=$false; fixture='Model-free frontend unit and browser fixtures; retained verified Host evidence'}
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
function SaveState { $state | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $statePath -Encoding UTF8 }
function RunStage([string]$Name,[string]$Executable,[string[]]$Arguments,[string]$WorkingDirectory=$v2) {
    $stdout=Join-Path $out ($Name+'.stdout.txt')
    $stderr=Join-Path $out ($Name+'.stderr.txt')
    $row=[ordered]@{name=$Name; executable=$Executable; arguments=$Arguments; exitCode=$null; stdoutSha256=$null; stderrSha256=$null}
    $state.stages += $row
    SaveState
    Write-Host ">> $Name"
    $quoted = @($Arguments | ForEach-Object {
        if ($_ -match '"') { throw 'Unexpected quoted argument' }
        if ($_ -match '\s') { '"'+$_+'"' } else { $_ }
    })
    $p=$null
    try {
        $p=Start-Process -FilePath $Executable -ArgumentList $quoted -WorkingDirectory $WorkingDirectory -NoNewWindow -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        $handle=$p.Handle
        while (!$p.WaitForExit(30000)) { Write-Host "$Name still running locally" }
        $row.exitCode=$p.ExitCode
        if ($null -eq $row.exitCode -or $row.exitCode -ne 0) { throw "Stage $Name failed: $($row.exitCode)" }
    } finally {
        if ($null -ne $p) { $p.Dispose() }
        if (Test-Path -LiteralPath $stdout) { $row.stdoutSha256=Hash $stdout; Get-Content -LiteralPath $stdout -Tail 35 | Write-Host }
        if (Test-Path -LiteralPath $stderr) { $row.stderrSha256=Hash $stderr; Get-Content -LiteralPath $stderr -Tail 35 | Write-Host }
        SaveState
    }
}


Write-Host "Evidence directory: $out"
SaveState
try {
    $priorCommit='4664f9c020db43669cc64b8976a53d146fefd251'
    $priorHash='08a582302f1ad8c1582937db1bd8b05c5d1b254679c3d1b547e1c1de124e4371'
    if ((Hash $AdvancedEvidence) -cne $priorHash) { throw 'Prior advanced evidence digest mismatch' }
    & git.exe -C $root merge-base --is-ancestor $priorCommit $ExpectedCommit
    if ($LASTEXITCODE -ne 0) { throw 'Prior advanced commit is not an ancestor' }
    $delta=@(Git @('diff','--name-only',$priorCommit,$ExpectedCommit))
    if (@($delta | Where-Object { $_ -cnotmatch '^(v2/src/CodingAssistant\.Web/(src/|tests/|package\.json$)|v2/Test-V9Integration\.ps1$|v2/docs/|docs/)' }).Count -ne 0) { throw 'Host or non-frontend changes require fresh Host evidence' }
    $priorDir=Join-Path $out 'verified-advanced'
    Expand-Archive -LiteralPath $AdvancedEvidence -DestinationPath $priorDir
    $priorManifest=Join-Path $priorDir 'v9-advanced-evidence.json'
    $old=Get-Content -LiteralPath $priorManifest -Raw | ConvertFrom-Json
    if ($old.commit -cne $priorCommit -or $old.branch -cne $branch -or $old.status -cne 'Passed' -or
        $old.marker -cne 'V9_ADVANCED_PASS_PENDING_READBACK' -or @($old.stages).Count -ne 11 -or
        @($old.stages | Where-Object { $null -eq $_.exitCode -or $_.exitCode -ne 0 }).Count -gt 0 -or
        $old.actualInferenceRequested -ne $false -or $old.generatedSourceExecuted -ne $false -or
        $old.executionEnabled -ne $false -or $old.protectedCaptureEnabled -ne $false -or @($old.files).Count -ne 44) {
        throw 'Prior advanced evidence invalid'
    }
    foreach ($entry in $old.files) {
        if ($entry.name -cnotmatch '^[A-Za-z0-9._-]+$') { throw 'Invalid prior artifact name' }
        $file=Join-Path $priorDir $entry.name
        if ((Hash $file) -cne $entry.sha256 -or (Get-Item -LiteralPath $file).Length -ne $entry.bytes) { throw "Prior artifact mismatch: $($entry.name)" }
    }
    foreach ($stage in $old.stages) {
        foreach ($stream in @('stdout','stderr')) {
            $key=$stream+'Sha256'
            $log=Join-Path $priorDir ($stage.name+'.'+$stream+'.txt')
            if ($stage.$key -cnotmatch '^[a-f0-9]{64}$' -or (Hash $log) -cne $stage.$key) { throw "Prior stage log mismatch: $($stage.name) $stream" }
        }
    }
    $contracts=[ordered]@{
        'product.generated.ts'='d551cb6b877e0d11750f2e726212b0828e9e5eb8'
        'next.generated.ts'='0b6486a1f1f332cffd3651de56d05d4e067846a1'
        'engineering.generated.ts'='9b8d32891c43817bcdfd3bf8524309d7b1b076d4'
        'advanced.generated.ts'='cf9ec38cf5275d2516a565b77ef4e52c9dae76eb'
        'capabilities.generated.ts'='c88d2b7282797a415894edb3f8f72975f8260ddd'
    }
    foreach ($name in $contracts.Keys) {
        $rel='v2/src/CodingAssistant.Web/src/product/generated/'+$name
        if ((Git @('rev-parse',('HEAD:'+$rel))) -cne $contracts[$name]) { throw "Retained Git contract drift: $name" }
        $retained=Join-Path $web ('src\product\generated\'+$name)
        $original=Join-Path $priorDir $name
        if ([IO.File]::ReadAllText($retained).Replace([string][char]13+[string][char]10,[string][char]10) -cne [IO.File]::ReadAllText($original)) { throw "Retained contract content drift: $name" }
    }
    $retainedManifest=Join-Path $out 'prior-advanced-evidence.json'
    Copy-Item -LiteralPath $priorManifest -Destination $retainedManifest
    $state['priorEvidence']=[ordered]@{commit=$priorCommit;zipSha256=$priorHash;manifestSha256=(Hash $retainedManifest);verifiedArtifactCount=44;verifiedContracts=$contracts;freshSchemaCaptureRequiredAtV97=$true}
    SaveState

    $compilerPackage=Join-Path $web 'node_modules\typescript\package.json'
    $package=Get-Content -LiteralPath (Join-Path $web 'package.json') -Raw | ConvertFrom-Json
    $installedVersion=if (Test-Path -LiteralPath $compilerPackage) {
        (Get-Content -LiteralPath $compilerPackage -Raw | ConvertFrom-Json).version
    } else { '' }
    if ($installedVersion -cne $package.devDependencies.typescript) {
        RunStage 'locked-install' 'cmd.exe' @('/d','/c','npm.cmd','ci','--ignore-scripts') $web
    }
    if (!(Test-Path -LiteralPath $compilerPackage) -or (Get-Content -LiteralPath $compilerPackage -Raw | ConvertFrom-Json).version -cne $package.devDependencies.typescript) { throw 'Locked compiler version mismatch' }
    RunStage 'frontend-unit' 'cmd.exe' @('/d','/c','npm.cmd','test') $web
    RunStage 'frontend-build' 'cmd.exe' @('/d','/c','npm.cmd','run','build') $web
    RunStage 'frontend-browser' 'cmd.exe' @('/d','/c','npm.cmd','run','test:browser') $web
    Guard
    $artifacts=@($retainedManifest)
    $artifacts+=@(Get-ChildItem -LiteralPath $out -File | Where-Object { $_.Name -like '*.stdout.txt' -or $_.Name -like '*.stderr.txt' } | ForEach-Object FullName)
    foreach ($path in $artifacts) {
        $state.files += [ordered]@{name=(Split-Path -Leaf $path);sha256=(Hash $path);bytes=(Get-Item -LiteralPath $path).Length}
    }
    $state.status='Passed'
    $state.marker='V9_INTEGRATION_PASS_PENDING_READBACK'
    SaveState
    $zip=Join-Path $out 'V9-Integration.zip'
    Compress-Archive -LiteralPath (@($artifacts)+@($statePath)) -DestinationPath $zip
    Write-Host '=========================================' -ForegroundColor Green
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Green
    Write-Host "Evidence ZIP: $zip"
    Write-Host "ZIP SHA256: $(Hash $zip)"
    Write-Host 'Frontend integration checkpoint only; fresh Host schema capture and V9.7 acceptance remain required.'
    Write-Host '=========================================' -ForegroundColor Green
} catch {
    $state.status='Failed'
    $state.marker='V9_INTEGRATION_FAIL'
    $state.error=$_.Exception.Message
    SaveState
    Write-Host "$($state.marker): $ExpectedCommit" -ForegroundColor Red
    Write-Host "Evidence directory: $out"
    throw
}
