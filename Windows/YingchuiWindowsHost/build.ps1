param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'artifacts\WindowsHost'))
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    & cmd.exe /d /c Native\build.cmd
    if ($LASTEXITCODE -ne 0) { throw 'Native capture build failed.' }
    & dotnet publish -c Release -r win-x64 --self-contained true -o $OutputDirectory --nologo
    if ($LASTEXITCODE -ne 0) { throw 'Windows host publish failed.' }
    Write-Host ([IO.Path]::GetFullPath($OutputDirectory))
} finally { Pop-Location }
