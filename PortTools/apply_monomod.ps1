param(
    [string]$SrcManaged = $(if ($env:ONGEKI_PC_DIR) { Join-Path $env:ONGEKI_PC_DIR "mu3_Data\Managed" } else { ".\pc_game\mu3_Data\Managed" }),
    [string]$MonoModRoot = $(if ($env:ONGEKI_PC_DIR) { Join-Path $env:ONGEKI_PC_DIR "BepInEx\monomod" } else { ".\pc_game\BepInEx\monomod" }),
    [string]$BepInExCore = $(if ($env:ONGEKI_PC_DIR) { Join-Path $env:ONGEKI_PC_DIR "BepInEx\core" } else { ".\pc_game\BepInEx\core" }),
    [string]$OutManaged = (Join-Path $PSScriptRoot "build\Managed_monomod")
)

$ErrorActionPreference = "Stop"

# PC-only or Android-conflicting MonoMod patches to skip
$skipPatterns = @(
    "AttractVideoPlayer", # Requires PC CriMana video playback
    "DisableEncryption",  # Already handled by OngekiPatcher
    "ExclusiveAudio",     # Windows WASAPI exclusive only
    "FrameRate",          # Conflicts with Android TargetFps + NotesManager 1:1 sync
    "LoadBoost"           # Conflicts with Android DataCacheHelper case-insensitive loader
)

if (-not (Test-Path $OutManaged)) {
    New-Item -ItemType Directory -Path $OutManaged -Force | Out-Null
}

Add-Type -Path (Join-Path $BepInExCore "Mono.Cecil.dll")
Add-Type -Path (Join-Path $BepInExCore "Mono.Cecil.Rocks.dll")
Add-Type -Path (Join-Path $BepInExCore "MonoMod.Utils.dll")
Add-Type -Path (Join-Path $BepInExCore "MonoMod.dll")

$allMods = Get-ChildItem -Path $MonoModRoot -Recurse -Filter "Assembly-CSharp.*.mm.dll" | Sort-Object FullName
$selectedMods = @()
$skippedMods = @()

foreach ($m in $allMods) {
    $isSkip = $false
    foreach ($pat in $skipPatterns) {
        if ($m.Name -like "*$pat*") {
            $isSkip = $true
            break
        }
    }
    if ($isSkip) {
        $skippedMods += $m.Name
    } else {
        $selectedMods += $m
    }
}

Write-Host "Applying $($selectedMods.Count) MonoMod patches (skipping $($skippedMods.Count): $($skippedMods -join ', '))..."

$mm = New-Object MonoMod.MonoModder
try {
    $mm.InputPath  = Join-Path $SrcManaged "Assembly-CSharp.dll"
    $mm.OutputPath = Join-Path $OutManaged "Assembly-CSharp.dll"
    $mm.ReadingMode = [Mono.Cecil.ReadingMode]::Immediate
    $mm.CleanupEnabled = $true
    $mm.MissingDependencyThrow = $false
    $mm.DependencyDirs.Add($SrcManaged)
    $mm.DependencyDirs.Add($BepInExCore)
    $mm.DependencyDirs.Add($MonoModRoot)
    foreach ($sub in (Get-ChildItem -Path $MonoModRoot -Directory)) {
        $mm.DependencyDirs.Add($sub.FullName)
    }

    $mm.Read()
    $mm.MapDependencies()

    foreach ($modFile in $selectedMods) {
        Write-Host "  + ReadMod: $($modFile.Name)"
        $mm.ReadMod($modFile.FullName)
    }

    $mm.MapDependencies()
    Write-Host "Running MonoMod AutoPatch..."
    $mm.AutoPatch()
    Write-Host "Writing patched Assembly-CSharp.dll -> $($mm.OutputPath)"
    $mm.Write()
}
finally {
    $mm.Dispose()
}

$fi = Get-Item (Join-Path $OutManaged "Assembly-CSharp.dll")
Write-Host "SUCCESS: MonoMod-patched Assembly-CSharp.dll ($($fi.Length) bytes) with $($selectedMods.Count) mods!"
