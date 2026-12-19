[CmdletBinding()]
param([switch]$Full)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$web = Join-Path $root 'src\CodingAssistant.Web'

Push-Location $root
try {
    Write-Host "CodingAssistant consolidated validation: $(git rev-parse --short HEAD)"
    dotnet build CodingAssistant.slnx
    dotnet format CodingAssistant.slnx --verify-no-changes
    dotnet test --solution CodingAssistant.slnx

    Push-Location $web
    try {
        if ($Full) { npm ci }
        npm test
        npm run build
        if ($Full) { npm run test:browser }
    }
    finally { Pop-Location }

    Write-Host 'CODINGASSISTANT CONSOLIDATED VALIDATION: PASSED'
}
finally { Pop-Location }
