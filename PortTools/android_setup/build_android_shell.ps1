param(
    [string]$BaseApk = $(if ($env:ONGEKI_BASE_APK) { $env:ONGEKI_BASE_APK } else { Join-Path (Split-Path -Parent $PSScriptRoot) "build\base_unity567_android.apk" }),
    [string]$SdkRoot = $(if ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { Join-Path $env:LOCALAPPDATA "Android\Sdk" }),
    [string]$BuildToolsVer = "34.0.0",
    [string]$PlatformVer = "android-34"
)

$ErrorActionPreference = "Stop"

$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$portTools = Split-Path -Parent $scriptDir
$workDir   = Join-Path $portTools "build\shell_work"
$outDir    = Join-Path $portTools "build\shell"
$bt        = Join-Path $SdkRoot "build-tools\$BuildToolsVer"
$androidJar = Join-Path $SdkRoot "platforms\$PlatformVer\android.jar"

if (Test-Path $workDir) { Remove-Item $workDir -Recurse -Force }
if (Test-Path $outDir)  { Remove-Item $outDir  -Recurse -Force }
New-Item -ItemType Directory -Path $workDir -Force | Out-Null
New-Item -ItemType Directory -Path $outDir  -Force | Out-Null

# 1. Extract base classes.dex + icon/banner PNGs from onx.apk
$resWork = Join-Path $workDir "res"
Copy-Item (Join-Path $scriptDir "res") $resWork -Recurse -Force
New-Item -ItemType Directory -Path (Join-Path $resWork "drawable-mdpi") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $resWork "drawable-xhdpi") -Force | Out-Null

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($BaseApk)
try {
    $map = @{
        "classes.dex"                        = (Join-Path $workDir "base_classes.dex")
        "res/drawable-mdpi-v4/app_icon.png"  = (Join-Path $resWork "drawable-mdpi\app_icon.png")
        "res/drawable-xhdpi-v4/app_banner.png" = (Join-Path $resWork "drawable-xhdpi\app_banner.png")
    }
    foreach ($k in $map.Keys) {
        $entry = $zip.GetEntry($k)
        if ($entry -eq $null) { throw "Missing $k in $BaseApk" }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $map[$k], $true)
    }
}
finally {
    $zip.Dispose()
}

# 2. Compile SetupActivity.java
$classesDir = Join-Path $workDir "classes"
New-Item -ItemType Directory -Path $classesDir -Force | Out-Null
$javaFiles = @(Get-ChildItem -Path (Join-Path $scriptDir "src") -Recurse -Filter "*.java" | ForEach-Object { $_.FullName })
Write-Host "Compiling Java sources ($($javaFiles.Count) files)..."
& javac -source 8 -target 8 -encoding UTF-8 -cp $androidJar -d $classesDir $javaFiles
if ($LASTEXITCODE -ne 0) { throw "javac failed" }

# 3. Merge compiled .class files with Unity base classes.dex via d8 (needs Java 11+)
$classFiles = @(Get-ChildItem -Path $classesDir -Recurse -Filter "*.class" | ForEach-Object { $_.FullName })
$java11Candidates = @(
    "C:\Program Files\Java\jdk-17",
    "C:\Program Files\Android\openjdk\jdk-21.0.8",
    "C:\Program Files\Android\Android Studio\jbr"
)
$d8JavaHome = $java11Candidates | Where-Object { Test-Path (Join-Path $_ "bin\java.exe") } | Select-Object -First 1
if (-not $d8JavaHome) { throw "Java 11+ JDK not found for d8.bat" }
$env:JAVA_HOME = $d8JavaHome
$env:PATH = (Join-Path $d8JavaHome "bin") + ";" + $env:PATH
Write-Host "Merging classes into classes.dex via d8 (using $d8JavaHome)..."
& (Join-Path $bt "d8.bat") --min-api 21 --lib $androidJar --output $outDir (Join-Path $workDir "base_classes.dex") $classFiles
if ($LASTEXITCODE -ne 0) { throw "d8 failed" }

# 4. Compile resources & AndroidManifest.xml via aapt2
$resZip = Join-Path $workDir "res_compiled.zip"
$shellApk = Join-Path $workDir "shell_res.apk"
Write-Host "Compiling Android resources & manifest via aapt2..."
& (Join-Path $bt "aapt2.exe") compile --dir $resWork -o $resZip
if ($LASTEXITCODE -ne 0) { throw "aapt2 compile failed" }

& (Join-Path $bt "aapt2.exe") link `
    -I $androidJar `
    --manifest (Join-Path $scriptDir "AndroidManifest.xml") `
    --min-sdk-version 21 `
    --target-sdk-version 25 `
    -o $shellApk `
    $resZip
if ($LASTEXITCODE -ne 0) { throw "aapt2 link failed" }

# 5. Extract binary AndroidManifest.xml, resources.arsc, and res/ into $outDir
$szip = [System.IO.Compression.ZipFile]::OpenRead($shellApk)
try {
    foreach ($entry in $szip.Entries) {
        if ($entry.FullName.EndsWith("/")) { continue }
        $dest = Join-Path $outDir ($entry.FullName.Replace("/", "\"))
        $parent = Split-Path -Parent $dest
        if (-not (Test-Path $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $dest, $true)
    }
}
finally {
    $szip.Dispose()
}

Write-Host "SUCCESS: Built Android shell overlay in $outDir"
Get-ChildItem $outDir -Recurse -File | Select-Object FullName, Length | Format-Table -AutoSize
