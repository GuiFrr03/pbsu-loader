param(
    [string]$Saida = "",
    [string]$Runtime = "win-x64"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($Saida)) {
    $Saida = Join-Path $repo "dist\mp-servidor"
}

$projeto = Join-Path $repo "PBSLoaderCommonMultiplayer.Server\PBSLoaderCommonMultiplayer.Server.csproj"
$kitOrigem = Join-Path $repo "PBSLoaderCommonMultiplayer.Server\kit"

if (Test-Path $Saida) {
    Remove-Item $Saida -Recurse -Force
}
New-Item -ItemType Directory -Path $Saida | Out-Null

# Dependente do runtime .NET 8 (ASP.NET Core 8.0), conforme fase-multiplayer.md (MP7).
dotnet publish $projeto -c Release -r $Runtime --no-self-contained -o $Saida --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item (Join-Path $kitOrigem "servidor.exemplo.toml") $Saida -Force
Copy-Item (Join-Path $kitOrigem "LEIA-ME.md") $Saida -Force

# Remove arquivos de depuração e documentação XML para enxugar o pacote de distribuição.
Get-ChildItem (Join-Path $Saida "*") -Include "*.pdb","*.xml" -File | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host "Kit mp-servidor gerado em: $Saida"
Get-ChildItem $Saida | Select-Object Name, Length | Format-Table -AutoSize
