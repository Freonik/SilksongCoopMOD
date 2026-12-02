# Prepara lib/ para compilar el mod: copia los ensamblados del juego instalado y saca el núcleo de BepInEx de su zip
# oficial, comprobando su SHA-256 contra tools/bepinex.json. Nada de esto se sube al repositorio (lib/ está ignorada).
#
# Uso: powershell -ExecutionPolicy Bypass -File tools/setup-dev.ps1 -GamePath "<carpeta de Hollow Knight Silksong>" -BepInExZip "<zip de BepInEx>"
param(
    [Parameter(Mandatory = $true)][string]$GamePath,
    [Parameter(Mandatory = $true)][string]$BepInExZip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$lib = Join-Path $root 'lib'
$managed = Join-Path $GamePath 'Hollow Knight Silksong_Data\Managed'

if (-not (Test-Path (Join-Path $managed 'Assembly-CSharp.dll'))) {
    throw "No encuentro Assembly-CSharp.dll en $managed. ¿Es la carpeta del juego?"
}

$pin = Get-Content (Join-Path $PSScriptRoot 'bepinex.json') -Raw | ConvertFrom-Json
$hash = (Get-FileHash $BepInExZip -Algorithm SHA256).Hash
if ($hash -ne $pin.sha256) {
    throw "El zip de BepInEx no es el fijado ($($pin.version)): SHA-256 $hash, se esperaba $($pin.sha256)"
}

New-Item -ItemType Directory -Force $lib, (Join-Path $lib 'bepinex') | Out-Null
Copy-Item (Join-Path $managed '*.dll') $lib -Force

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $BepInExZip))
try {
    foreach ($name in 'BepInEx.dll', '0Harmony.dll') {
        $entry = $zip.Entries | Where-Object { $_.FullName -eq "BepInEx/core/$name" }
        if (-not $entry) { throw "El zip no trae BepInEx/core/$name" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $lib "bepinex\$name"), $true)
    }
} finally {
    $zip.Dispose()
}

Write-Host "lib/ lista: juego y BepInEx $($pin.version)"
