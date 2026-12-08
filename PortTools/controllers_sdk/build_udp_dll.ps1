$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = Join-Path $scriptDir "UdpMu3ioController.cs"
$outDir = Join-Path (Split-Path -Parent $scriptDir) "build\controllers"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outDll = Join-Path $outDir "UdpMu3ioController.dll"

$gmcs = "C:\Program Files\Unity\Editor\Data\Mono\bin\gmcs.bat"
if (Test-Path $gmcs) {
    Write-Host "[ControllerSDK] Compiling UdpMu3ioController.dll with Unity gmcs..."
    & $gmcs -target:library -out:$outDll $src
    if ($LASTEXITCODE -ne 0) { throw "gmcs failed with exit code $LASTEXITCODE" }
} else {
    $csc = Get-ChildItem "C:\Windows\Microsoft.NET\Framework\v3.5\csc.exe","C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
    if (-not $csc) { throw "Neither Unity gmcs.bat nor .NET csc.exe was found." }
    Write-Host "[ControllerSDK] Compiling UdpMu3ioController.dll with $($csc.FullName)..."
    & $csc.FullName /nologo /target:library /out:$outDll $src
    if ($LASTEXITCODE -ne 0) { throw "csc failed with exit code $LASTEXITCODE" }
}

$fi = Get-Item $outDll
Write-Host "[ControllerSDK] Built $outDll ($($fi.Length) bytes)"
