param([string]$Out = 'dist')
# Собирает всё в dist\ (или в -Out). Перед сборкой останавливает запущенный из dist резидентный процесс.
$ErrorActionPreference = 'Stop'
$dist = Join-Path $PSScriptRoot $Out
if (Test-Path "$dist\emc.exe") { Start-Process "$dist\emc.exe" '--quit' -Wait; Start-Sleep -Milliseconds 500 }
# Native AOT ищет линкер через vswhere
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
foreach ($p in 'Emc.Host', 'Emc.Launcher') {
    dotnet publish "$PSScriptRoot\src\$p" -c Release -r win-x64 -o $dist -v q --nologo
    if ($LASTEXITCODE) { throw "Сборка $p не удалась" }
}
# Лицензии библиотек обязаны ехать вместе с готовой сборкой
Copy-Item "$PSScriptRoot\LICENSE", "$PSScriptRoot\README.md", "$PSScriptRoot\licenses" $dist -Recurse -Force
