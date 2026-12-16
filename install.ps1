param([switch]$NoStart)
$ErrorActionPreference = 'Stop'
$destination = Join-Path $env:LOCALAPPDATA 'CodexMetricsExtension'
$binary = Join-Path $PSScriptRoot 'bin/CodexMetricsExtension.exe'
if (-not (Test-Path -LiteralPath $binary)) { & (Join-Path $PSScriptRoot 'build.ps1') }
$running = @(Get-Process -Name CodexMetricsExtension -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $destination 'CodexMetricsExtension.exe') })
$running | Stop-Process
$running | Wait-Process -Timeout 10 -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Path $destination -Force | Out-Null
Copy-Item -LiteralPath $binary -Destination (Join-Path $destination 'CodexMetricsExtension.exe') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.ps1') -Destination $destination -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md') -Destination $destination -Force
foreach ($name in @('.agents', '.codex-plugin', 'assets', 'service.py', 'codex-tools.ps1')) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $name) -Destination $destination -Recurse -Force
}
$python = (Get-Command python -ErrorAction Stop).Source
$bridge = Join-Path $destination 'service.py'
@{mcpServers = @{'codex-metrics' = @{command = $python; args = @('-I', '-B', '-u', $bridge)}}} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $destination '.mcp.json') -Encoding UTF8
. (Join-Path $destination 'codex-tools.ps1')
$codexCli = Find-CodexCli
& $codexCli plugin marketplace add $destination
if ($LASTEXITCODE -ne 0) { throw 'Plugin marketplace registration failed.' }
& $codexCli plugin add 'codex-metrics@ershi34-metrics'
if ($LASTEXITCODE -ne 0) { throw 'Plugin installation failed.' }
$shell = New-Object -ComObject WScript.Shell
$programs = [Environment]::GetFolderPath('Programs')
$shortcut = $shell.CreateShortcut((Join-Path $programs 'Codex Metrics Extension.lnk'))
$shortcut.TargetPath = Join-Path $destination 'CodexMetricsExtension.exe'
$shortcut.WorkingDirectory = $destination
$shortcut.Save()
$removeShortcut = $shell.CreateShortcut((Join-Path $programs 'Uninstall Codex Metrics Extension.lnk'))
$removeShortcut.TargetPath = Join-Path $env:WINDIR 'System32/WindowsPowerShell/v1.0/powershell.exe'
$removeShortcut.Arguments = '-NoProfile -ExecutionPolicy Bypass -File "' + (Join-Path $destination 'uninstall.ps1') + '"'
$removeShortcut.WindowStyle = 7
$removeShortcut.Save()
if (-not $NoStart) { Start-Process -FilePath (Join-Path $destination 'CodexMetricsExtension.exe') -WindowStyle Hidden }
Write-Host ('Installed: ' + $destination)
Write-Host 'Use the Start menu shortcut to launch; use the tray menu to exit.'
