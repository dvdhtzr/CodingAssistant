# Owner-local, model-free qualification of AO3 protected qualified protocol.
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
$log = Join-Path ([IO.Path]::GetTempPath()) ('ca-ao3-protected-protocol-' + [Guid]::NewGuid().ToString('N') + '.log')

function Invoke-Checked {
    param([string] $Executable, [string[]] $Arguments)
    # All arguments below are fixed, whitespace-free tokens. Redirect the native
    # process handles, rather than relying on PowerShell to capture console output.
    $command = ">> $Executable $($Arguments -join ' ')"
    Write-Host $command
    Add-Content -LiteralPath $log -Value $command
    $stage = if ($Executable -eq 'cmd.exe') { ('npm-' + (($Arguments[3..($Arguments.Count - 1)] -join '-') -replace '[^a-zA-Z0-9_-]', '-')) } else { $Arguments[0] }
    $stdout = "$log.$stage.stdout.txt"
    $stderr = "$log.$stage.stderr.txt"
    $process = Start-Process -FilePath $Executable -ArgumentList $Arguments -WorkingDirectory (Get-Location).Path `
        -NoNewWindow -Wait -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    $exitCode = $process.ExitCode
    foreach ($file in @($stdout, $stderr)) {
        Add-Content -LiteralPath $log -Value "Output: $file"
        Get-Content -LiteralPath $file | Add-Content -LiteralPath $log
    }
    Add-Content -LiteralPath $log -Value "Exit code: $exitCode"
    if ($exitCode -ne 0) {
        Write-Host "Failed stage: $stage | exit code: $exitCode" -ForegroundColor Red
        $matches = @(Select-String -LiteralPath $stdout, $stderr `
            -Pattern '^\s*failed ', 'Assert\.', 'Exception:', 'error [A-Z]+[0-9]+:', 'Test run summary:' `
            -Context 0,8)
        if ($matches.Count -gt 0) {
            $matches | Select-Object -First 20 | ForEach-Object { Write-Host $_.ToString() }
        } else {
            Get-Content -LiteralPath $stdout -Tail 60 | Write-Host
            Get-Content -LiteralPath $stderr -Tail 60 | Write-Host
        }
        throw "Command failed ($exitCode): $command. See $stdout and $stderr"
    }
    Get-Content -LiteralPath $stdout -Tail 12 | Write-Host
    Get-Content -LiteralPath $stderr -Tail 12 | Write-Host
}

Push-Location $v2
try {
    Write-Host "AO3 protected qualified protocol | commit $head"
    Invoke-Checked dotnet @('format', 'CodingAssistant.slnx', '--verify-no-changes')
    Invoke-Checked dotnet @('build', 'CodingAssistant.slnx')
    Invoke-Checked dotnet @('test', '--solution', 'CodingAssistant.slnx', '--no-build', '--output', 'Detailed', '--no-progress', '--no-ansi')
    Invoke-Checked dotnet @('ef', 'migrations', 'has-pending-model-changes',
        '--project', 'src\CodingAssistant.Infrastructure', '--startup-project', 'src\CodingAssistant.Infrastructure')
    Push-Location (Join-Path $v2 'src\CodingAssistant.Web')
    try {
        # npm.cmd is a cmd script; run it through the native command interpreter,
        # preserving the same per-stage capture and fail-fast checks.
        Invoke-Checked cmd.exe @('/d', '/c', 'npm.cmd', 'ci')
        Invoke-Checked cmd.exe @('/d', '/c', 'npm.cmd', 'audit', '--omit=dev')
        Invoke-Checked cmd.exe @('/d', '/c', 'npm.cmd', 'audit')
        Invoke-Checked cmd.exe @('/d', '/c', 'npm.cmd', 'test')
        Invoke-Checked cmd.exe @('/d', '/c', 'npm.cmd', 'run', 'build')
        Invoke-Checked cmd.exe @('/d', '/c', 'npm.cmd', 'run', 'test:browser')
    } finally { Pop-Location }
    Write-Host 'AO3_PROTECTED_PROTOCOL_PASS' -ForegroundColor Green
    Write-Host "Commit: $head"
} finally {
    Pop-Location
    Write-Host "Diagnostic log: $log"
}
