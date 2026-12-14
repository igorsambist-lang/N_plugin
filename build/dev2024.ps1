# Dev build of the module for Revit 2024 (AddIn Manager): build + copy DLLs to dist\dev2024.
# Each build gets a unique AssemblyVersion so AddIn Manager can load a fresh copy without restarting Revit.
# Usage: powershell -File build\dev2024.ps1
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot\..").Path
$stamp = (Get-Date).Hour % 10 * 3600 + (Get-Date).Minute * 60 + (Get-Date).Second

Push-Location $root
& dotnet build src\NPlugin.Revit2024\NPlugin.Revit2024.csproj -c Release --nologo -p:Version=1.0.$stamp.0
$exit = $LASTEXITCODE
Pop-Location
if ($exit -ne 0) { throw "Build failed with exit code $exit" }

$src = Join-Path $root 'src\NPlugin.Revit2024\bin\Release'
$dest = Join-Path $root 'dist\dev2024'
New-Item -ItemType Directory -Force $dest | Out-Null
Get-ChildItem $src -Filter *.dll | Copy-Item -Destination $dest -Force
Write-Host ""
Write-Host "Done: $dest" -ForegroundColor Green
Write-Host "AddIn Manager -> Load assembly: $dest\NPlugin.dll"
Write-Host "  plugin window:  NPlugin.Commands.HeatLossCommand"
Write-Host "  calculators:    NPlugin.Commands.CalcsCommand"
Write-Host "  selftest:       NPlugin.Commands.SelfTestCommand (report in TEMP\<sandbox>\NPluginHeatLossSelfTest\result.txt)"
Write-Host "Disable the installed plugin for dev sessions: powershell -File tools\plugin-toggle.ps1 -Off"
Write-Host ""
Write-Host "ВНИМАНИЕ: пересобираются NPlugin.Core/NPlugin.UI (их версия = версия NPlugin.dll)." -ForegroundColor Yellow
Write-Host "  AddIn Manager в текущей сессии Revit держит старые зависимости в памяти ->" -ForegroundColor Yellow
Write-Host "  после пересборки зависимостей ПЕРЕЗАПУСТИТЕ Revit, иначе TypeLoadException." -ForegroundColor Yellow
