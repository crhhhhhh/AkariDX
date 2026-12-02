param(
    [string]$NdkRoot = $(if ($env:ANDROID_NDK_HOME) { $env:ANDROID_NDK_HOME } else { Get-ChildItem (Join-Path $env:LOCALAPPDATA "Android\Sdk\ndk") -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending | Select-Object -First 1 -ExpandProperty FullName }),
    [switch]$RegenerateStubs
)
$ErrorActionPreference = "Stop"
if (-not $NdkRoot) { throw "Android NDK not found. Pass -NdkRoot or set ANDROID_NDK_HOME." }
$ndkBin = Join-Path $NdkRoot "toolchains\llvm\prebuilt\windows-x86_64\bin"
$cc = Join-Path $ndkBin "armv7a-linux-androideabi21-clang.cmd"
$srcDir = $PSScriptRoot
$outDir = Join-Path (Split-Path -Parent $srcDir) "build\libs\armeabi-v7a"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

if ($RegenerateStubs) { python (Join-Path $srcDir "gen_cri_stub.py") }

$libs = @(
    @{ src = "preload.c";        out = "libPreLoad.so" },
    @{ src = "chiffre.c";        out = "libchiffre.so" },
    @{ src = "qr_image.c";       out = "libQR_Image.so" },
    @{ src = "libhttp.c";        out = "libhttp.so" },
    @{ src = "cri_ware_unity.c"; out = "libcri_ware_unity.so" },
    @{ src = "cri_mana_vpx.c";   out = "libcri_mana_vpx.so" }
)

foreach ($lib in $libs) {
    $srcPath = Join-Path $srcDir $lib.src
    $outPath = Join-Path $outDir $lib.out
    Write-Host "Compiling $($lib.out)..."
    & $cc -shared -fPIC -O2 -Wall -Wno-unused-function -o $outPath $srcPath -llog
    if ($LASTEXITCODE -ne 0) { throw "Failed to compile $($lib.out)" }
}
Get-ChildItem $outDir | Select-Object Name, Length | Format-Table -AutoSize
