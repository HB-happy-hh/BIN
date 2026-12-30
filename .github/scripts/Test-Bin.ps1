#requires -Version 7.0
[CmdletBinding()]
param([switch]$Desktop)

$ErrorActionPreference = 'Stop'

function Invoke-BinDotnet([string[]]$Arguments) {
    Write-Host "dotnet $($Arguments -join ' ')"
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments -join ' ') failed with exit code $LASTEXITCODE."
    }
}

Push-Location -LiteralPath (Join-Path $PSScriptRoot '..\..')
try {
    # Each suite is a console application with its own assertions.
    foreach ($suite in 'SelectionTests', 'ChromeRegression', 'GlossaryTests', 'DeepSeekTests',
                       'CloudRoutingTests', 'KeyStoreTests', 'UpdateTests', 'InstallerTests') {
        Invoke-BinDotnet @('run', '--project', "tests/$suite", '-c', 'Release')
    }

    # The full desktop suite already includes the update preview checks.
    $mode = if ($Desktop) { '--native-menus' } else { '--update-preview' }
    Invoke-BinDotnet @('build', 'tests/UiTests', '-c', 'Release')
    Invoke-BinDotnet @('run', '--project', 'tests/UiTests', '-c', 'Release', '--no-build', '--', $mode)
    Invoke-BinDotnet @('build', 'tests/DragTests', '-c', 'Release')
}
finally { Pop-Location }
