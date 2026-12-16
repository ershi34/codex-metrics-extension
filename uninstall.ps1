$ErrorActionPreference = 'Stop'
$destination = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'CodexMetricsExtension'))
$expectedParent = [IO.Path]::GetFullPath($env:LOCALAPPDATA).TrimEnd([IO.Path]::DirectorySeparatorChar)
if ([IO.Path]::GetDirectoryName($destination) -ne $expectedParent -or [IO.Path]::GetFileName($destination) -ne 'CodexMetricsExtension') { throw 'Unexpected install directory.' }
Get-Process -Name CodexMetricsExtension -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $destination 'CodexMetricsExtension.exe') } | Stop-Process
if (Test-Path -LiteralPath (Join-Path $destination 'codex-tools.ps1')) {
    . (Join-Path $destination 'codex-tools.ps1')
    $codexCli = Find-CodexCli
    & $codexCli plugin remove 'codex-metrics@ershi34-metrics'
    if ($LASTEXITCODE -ne 0) { throw 'Could not remove the Codex plugin.' }
    & $codexCli plugin marketplace remove 'ershi34-metrics'
    if ($LASTEXITCODE -ne 0) { throw 'Could not remove the plugin marketplace.' }
}
$programs = [Environment]::GetFolderPath('Programs')
foreach ($name in @('Codex Metrics Extension.lnk', 'Uninstall Codex Metrics Extension.lnk')) {
    $shortcut = Join-Path $programs $name
    if (Test-Path -LiteralPath $shortcut) { Remove-Item -LiteralPath $shortcut -Force }
}
if (Test-Path -LiteralPath $destination) { Remove-Item -LiteralPath $destination -Recurse -Force }
Write-Host 'Codex Metrics Extension uninstalled.'
