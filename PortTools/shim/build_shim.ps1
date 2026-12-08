$ErrorActionPreference = "Stop"
$gmcs = "C:\Program Files\Unity\Editor\Data\Mono\bin\gmcs.bat"
$unityEngine = "C:\Program Files\Unity\Editor\Data\PlaybackEngines\AndroidPlayer\Variations\mono\Managed\UnityEngine.dll"
$amDaemon = "D:\sddt\mu3_Data\Managed\AMDaemon.NET.dll"
$outDir = "D:\OngekiDX\PortTools\build\Managed"
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

$outDll = Join-Path $outDir "OngekiAndroidShim.dll"
$srcDir = $PSScriptRoot
$sources = @(
    (Join-Path $srcDir "PathRedirect.cs"),
    (Join-Path $srcDir "OngekiSettings.cs"),
    (Join-Path $srcDir "OngekiTouchUI.cs"),
    (Join-Path $srcDir "AMDaemonBackend.cs"),
    (Join-Path $srcDir "NativeShims.cs"),
    (Join-Path $srcDir "DataCacheHelper.cs"),
    (Join-Path $srcDir "AssetBundleShim.cs"),
    (Join-Path $srcDir "LzmaDecoder.cs"),
    (Join-Path $srcDir "ModLoader.cs"),
    (Join-Path $srcDir "ControllerDllManager.cs"),
    (Join-Path $srcDir "PureDeflateStream.cs"),
    (Join-Path $srcDir "HcaDecoder.cs"),
    (Join-Path $srcDir "CriAudioEngine.cs")
)

Write-Host "Compiling OngekiAndroidShim.dll with Unity 5.6 gmcs..."
& $gmcs -target:library -out:$outDll -define:UNITY_ANDROID -r:$unityEngine -r:$amDaemon @sources
if ($LASTEXITCODE -ne 0) { throw "Failed to compile OngekiAndroidShim.dll" }
Get-Item $outDll | Select-Object Name, Length
