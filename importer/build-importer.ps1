# Gera importer\build\publish\FarewellImporter.exe. Precisa do SDK do .NET 10.
$ErrorActionPreference='Stop'
if(!(Get-Command dotnet -ErrorAction SilentlyContinue) -or !(dotnet --list-sdks | Where-Object { $_ -match '^1\d\.' })) {
    throw 'SDK do .NET 10 nao encontrado. Instale por https://dotnet.microsoft.com/download/dotnet/10.0'
}
$out=Join-Path $PSScriptRoot 'build\publish'
dotnet publish (Join-Path $PSScriptRoot 'App') -c Release -o $out --nologo
if($LASTEXITCODE) { throw 'Falha na compilacao do FarewellImporter.exe' }
$exe=Join-Path $out 'FarewellImporter.exe'
Write-Host "Pronto: $exe"
Write-Host "SHA-256: $((Get-FileHash $exe -Algorithm SHA256).Hash)"
