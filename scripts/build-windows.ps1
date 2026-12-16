# Build do Dayflow para Windows 10/11 x64: .exe autocontido (não precisa instalar .NET nem Windows App SDK).
# Pré-requisitos (só na máquina de build): .NET SDK 10 + `dotnet workload install maui-windows`.
# Saída: artifacts/windows/Dayflow/Dayflow.App.exe, o zip portátil e, se o Inno Setup 6 estiver instalado, o instalador.
param([string]$Rid = "win-x64")
$ErrorActionPreference = "Stop"
Set-Location (Join-Path $PSScriptRoot "..")

dotnet test tests/Dayflow.Core.Tests -c Release
if ($LASTEXITCODE -ne 0) { throw "Testes falharam" }

$versao = (Select-Xml -Path src/Dayflow.App/Dayflow.App.csproj -XPath "//ApplicationDisplayVersion").Node.InnerText
$saida = "artifacts/windows/Dayflow"
if (Test-Path $saida) { Remove-Item $saida -Recurse -Force }

dotnet publish src/Dayflow.App -f net10.0-windows10.0.19041.0 -c Release -r $Rid -o $saida
if ($LASTEXITCODE -ne 0) { throw "Publish falhou" }

$zip = "artifacts/windows/dayflow-$versao-windows-x64.zip"
Compress-Archive -Path "$saida/*" -DestinationPath $zip -Force
Write-Host "Portátil: $zip"

$iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if ($iscc) {
    & $iscc "/DVersao=$versao" "/DOrigem=$((Resolve-Path $saida).Path)" "/O$((Resolve-Path artifacts/windows).Path)" scripts/dayflow-windows.iss
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup falhou" }
    Write-Host "Instalador: artifacts/windows/dayflow-$versao-windows-x64-setup.exe"
} else {
    Write-Host "Inno Setup 6 não encontrado: só o zip portátil foi gerado (winget install JRSoftware.InnoSetup)."
}
