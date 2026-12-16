param(
    [Parameter(Mandatory = $true)][string]$Chave,
    [string]$Notas = "",
    [string]$Alvo = "",
    [switch]$Publicar
)

# Gera o zip do mp-servidor, assina o envelope .release.json (ADR-MP9) e, com -Publicar, cria a release
# mp-servidor-vX.Y.Z no GitHub com os dois arquivos. Sem -Publicar, só deixa os arquivos em dist/.

$ErrorActionPreference = "Stop"
$repo = Split-Path -Parent $PSScriptRoot
$projeto = Join-Path $repo "PBSLoaderCommonMultiplayer.Server\PBSLoaderCommonMultiplayer.Server.csproj"
$versao = ([xml](Get-Content $projeto -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if ($versao -notmatch '^\d+\.\d+\.\d+$') { throw "Versão X.Y.Z não encontrada em $projeto" }

$kit = Join-Path $repo "dist\mp-servidor"
$zip = Join-Path $repo "dist\mp-servidor-$versao.zip"
$envelope = Join-Path $repo "dist\mp-servidor-$versao.release.json"

& (Join-Path $PSScriptRoot "empacotar-servidor.ps1") -Saida $kit
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (Test-Path (Join-Path $kit "servidor.toml")) { throw "O kit não pode levar servidor.toml" }

Remove-Item $zip, $envelope -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($kit, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

# O assinar-release confere o envelope com a chave pública embutida e falha se a chave privada for outra.
dotnet (Join-Path $kit "mp-servidor.dll") assinar-release --chave $Chave --zip $zip
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "Pronto: $zip e $envelope"
if (-not $Publicar) { exit 0 }

$tag = "mp-servidor-v$versao"
$argumentos = @("release", "create", $tag, $zip, $envelope, "--title", "mp-servidor $versao", "--latest=false")
if ($Alvo) { $argumentos += @("--target", $Alvo) }
if ($Notas) { $argumentos += @("--notes-file", $Notas) } else { $argumentos += @("--notes", "mp-servidor $versao") }
# A release "Latest" do repositório é a do mod; a do servidor nunca toma esse lugar.
gh @argumentos
exit $LASTEXITCODE
