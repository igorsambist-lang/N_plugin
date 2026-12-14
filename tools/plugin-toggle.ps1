# Временное отключение/включение установленного плагина (чтобы dev-сборка из AddIn Manager была единственной).
# Использование: powershell -File tools\plugin-toggle.ps1 -Off   /   -On
param(
    [switch]$Off,
    [switch]$On
)
$ErrorActionPreference = 'Stop'
$addin = Join-Path $env:APPDATA 'Autodesk\Revit\Addins\2024\NPlugin.addin'
$disabled = $addin + '.off'

if ($Off) {
    if (Test-Path $addin) { Rename-Item $addin $disabled; Write-Host 'Плагин отключён (NPlugin.addin -> .off). Перезапустите Revit.' }
    else { Write-Host 'NPlugin.addin не найден — возможно, уже отключён.' }
}
if ($On) {
    if (Test-Path $disabled) { Rename-Item $disabled $addin; Write-Host 'Плагин включён. Перезапустите Revit.' }
    else { Write-Host 'Отключённый манифест не найден.' }
}
