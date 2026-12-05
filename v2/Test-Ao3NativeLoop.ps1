# Owner-local, model-free qualification of AO3 native loop and durable authority.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-f0-9]{40}$')]
    [string] $ExpectedCommit
)
$ErrorActionPreference = 'Stop'
$v2 = $PSScriptRoot
$root = Split-Path -Parent $v2
$expectedRoot = Join-Path $env:USERPROFILE 'source\repos\CodingAssistant-Observatory'
if ($env:OS -ne 'Windows_NT') { throw 'Owner Windows qualification required.' }
if ([IO.Path]::GetFullPath($root) -ine [IO.Path]::GetFullPath($expectedRoot)) {
    throw 'Refusing to run outside the dedicated Observatory worktree.'
}
$head = & git -C $root rev-parse HEAD
if ($LASTEXITCODE -ne 0 -or $head -cne $ExpectedCommit) { throw "Unexpected HEAD: $head" }
$dirty = & git -C $root status --porcelain
if ($LASTEXITCODE -ne 0 -or $dirty) { throw 'Worktree is dirty or unavailable.' }
$log = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao3-native-loop-' + [Guid]::NewGuid().ToString('N') + '.log')

function Invoke-Checked {
    param([string] $Executable, [string[]] $Arguments)
    $command = ">> $Executable $($Arguments -join ' ')"
    Write-Host $command
    Add-Content -LiteralPath $log -Value $command
    & $Executable @Arguments 2>&1 | Tee-Object -FilePath $log -Append
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) { throw "Command failed ($exitCode): $Executable. See $log" }
}

Push-Location $v2
try {
    Write-Host "AO3 native loop and durable authority | commit $head"
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('test', '--solution', 'CodingAssistant.slnx', '--no-build', '--output', 'Detailed')
    Invoke-Checked dotnet @('ef', 'migrations', 'has-pending-model-changes',
        '--project', 'src\CodingAssistant.Infrastructure', '--startup-project', 'src\CodingAssistant.Infrastructure')
    Write-Host 'AO3_NATIVE_LOOP_PASS' -ForegroundColor Green
    Write-Host "Commit: $head"
} finally {
    Pop-Location
    Write-Host "Diagnostic log: $log"
}
