[CmdletBinding()]
param([switch]$Full)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$web = Join-Path $root 'src\CodingAssistant.Web'

# $ErrorActionPreference does not apply to native programs. Every build and test command
# must go through this function, or its failure would be ignored and reported as PASSED.
function Invoke-Checked([string]$Name, [scriptblock]$Command) {
    $global:LASTEXITCODE = 0
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "CODINGASSISTANT CONSOLIDATED VALIDATION: FAILED at '$Name' (exit code $LASTEXITCODE)"
    }
}

Push-Location $root
try {
    Write-Host "CodingAssistant consolidated validation: $(git rev-parse --short HEAD)"
    Invoke-Checked 'dotnet build' { dotnet build CodingAssistant.slnx }
    Invoke-Checked 'dotnet format' { dotnet format CodingAssistant.slnx --verify-no-changes }
    Invoke-Checked 'dotnet test' { dotnet test --solution CodingAssistant.slnx }

    Push-Location $web
    try {
        if ($Full) { Invoke-Checked 'npm ci' { npm ci } }
        Invoke-Checked 'npm test' { npm test }
        Invoke-Checked 'npm run build' { npm run build }
        if ($Full) { Invoke-Checked 'npm run test:browser' { npm run test:browser } }
    }
    finally { Pop-Location }

    Write-Host 'CODINGASSISTANT CONSOLIDATED VALIDATION: PASSED'
}
finally { Pop-Location }
