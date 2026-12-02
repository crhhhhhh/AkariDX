param(
    [switch]$ApkOnly,
    [int]$MaxLevel = 18
)
$ErrorActionPreference = "Continue"

$sdkRoot = if ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { Join-Path $env:LOCALAPPDATA "Android\Sdk" }
$bt = Join-Path $sdkRoot "build-tools\34.0.0"
$adb = Join-Path $sdkRoot "platform-tools\adb.exe"
$outDir = Join-Path $PSScriptRoot "build\out"
$keystore = Join-Path $outDir "debug.keystore"
$unsignedApk = Join-Path $outDir "OngekiDX_unsigned.apk"
$alignedApk  = Join-Path $outDir "OngekiDX_aligned.apk"
$signedApk   = Join-Path $outDir "OngekiDX.apk"
$obbFile     = Join-Path $outDir "main.1.com.OngekiDX.obb"

# 1. Build APK (+ OBB if requested)
$pyArgs = @((Join-Path $PSScriptRoot "build_apk.py"), "--max-level", "$MaxLevel")
if ($ApkOnly) { $pyArgs += "--apk-only" }
python @pyArgs
if ($LASTEXITCODE -ne 0) { throw "build_apk.py failed" }

# 2. Ensure debug keystore
if (-not (Test-Path $keystore)) {
    Write-Host "Creating debug keystore..."
    keytool -genkeypair -v -keystore $keystore -storepass android -alias androiddebugkey -keypass android -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=OngekiDX,O=Android,C=US" 2>&1 | Out-Null
}

# 3. zipalign + apksigner
Write-Host "Aligning & signing APK..."
& (Join-Path $bt "zipalign.exe") -f -p 4 $unsignedApk $alignedApk
if ($LASTEXITCODE -ne 0) { throw "zipalign failed" }
& (Join-Path $bt "apksigner.bat") sign --ks $keystore --ks-pass pass:android --key-pass pass:android --out $signedApk $alignedApk
if ($LASTEXITCODE -ne 0) { throw "apksigner failed" }

# Also copy final APK to PortTools/build/out/OngekiDX_v2.apk
Copy-Item $signedApk (Join-Path $outDir "OngekiDX_v2.apk") -Force
Write-Host "Signed APK ready: $signedApk"

# 4. Push OBB if not ApkOnly
if (-not $ApkOnly -and (Test-Path $obbFile)) {
    Write-Host "Pushing OBB to tablet..."
    & $adb shell "mkdir -p /sdcard/Android/obb/com.OngekiDX"
    & $adb push $obbFile "/sdcard/Android/obb/com.OngekiDX/main.1.com.OngekiDX.obb"
    if ($LASTEXITCODE -ne 0) { throw "adb push OBB failed" }
}

# 5. Install APK & grant permissions
Write-Host "Installing APK on tablet..."
& $adb install -r -g $signedApk
if ($LASTEXITCODE -ne 0) { throw "adb install failed" }

# Grant storage permissions explicitly for Android 16
& $adb shell "pm grant com.OngekiDX android.permission.READ_EXTERNAL_STORAGE 2>/dev/null; pm grant com.OngekiDX android.permission.WRITE_EXTERNAL_STORAGE 2>/dev/null; appops set com.OngekiDX LEGACY_STORAGE allow 2>/dev/null; appops set com.OngekiDX MANAGE_EXTERNAL_STORAGE allow 2>/dev/null" | Out-Null

# 6. Clear logcat & launch
Write-Host "Launching com.OngekiDX..."
& $adb logcat -c
& $adb shell "am force-stop com.OngekiDX"
& $adb shell "am start -n com.OngekiDX/.SetupActivity"
Write-Host "Launched! Waiting 8 seconds for boot logs..."
Start-Sleep -Seconds 8
& $adb logcat -d -s Unity:V AndroidRuntime:E DEBUG:F libc:F | Select-Object -Last 90
