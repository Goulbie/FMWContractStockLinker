$gameDir = "C:\Program Files (x86)\Steam\steamapps\common\Farm Manager World"
$srcBepInExDir = "C:\Users\Skunk\.gemini\antigravity\scratch\FMW_UIMod\bepinex"
$dllPath = "C:\Users\Skunk\.gemini\antigravity\scratch\FMW_UIMod\FMWContractStockLinker.dll"

if (-not (Test-Path $gameDir)) {
    Write-Error "Game folder not found at $gameDir"
    exit 1
}

Write-Output "Installing BepInEx files..."
try {
    # Copy BepInEx files from source folder into game root
    Copy-Item -Path "$srcBepInExDir\*" -Destination $gameDir -Recurse -Force
    Write-Output "BepInEx files copied successfully."

    # Ensure BepInEx\plugins folder exists
    $pluginsDir = Join-Path $gameDir "BepInEx\plugins"
    if (-not (Test-Path $pluginsDir)) {
        New-Item -ItemType Directory -Force -Path $pluginsDir | Out-Null
        Write-Output "Created BepInEx/plugins directory."
    }

    # Copy the mod DLL
    Copy-Item -Path $dllPath -Destination $pluginsDir -Force
    Write-Output "Mod DLL copied to plugins directory successfully."
    
    Write-Output "Installation completed successfully!"
}
catch {
    Write-Error "Installation failed: $_"
    exit 1
}
