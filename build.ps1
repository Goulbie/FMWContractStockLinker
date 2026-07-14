$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    $csc = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe"
}

if (-not (Test-Path $csc)) {
    Write-Error "C# compiler (csc.exe) not found!"
    exit 1
}

$gameDir = "C:\Program Files (x86)\Steam\steamapps\common\Farm Manager World"
$managedDir = Join-Path $gameDir "FarmManagerWorld_Data\Managed"

if (-not (Test-Path $managedDir)) {
    Write-Error "Game managed directory not found at $managedDir!"
    exit 1
}

$outputDll = "FMWContractStockLinker.dll"
$sourceFile = "FMWContractStockLinker.cs"

Write-Output "Compiling $sourceFile..."

$references = @(
    "Libs\BepInEx.dll",
    "Libs\0Harmony.dll",
    (Join-Path $managedDir "mscorlib.dll"),
    (Join-Path $managedDir "System.dll"),
    (Join-Path $managedDir "System.Core.dll"),
    (Join-Path $managedDir "netstandard.dll"),
    (Join-Path $managedDir "UnityEngine.dll"),
    (Join-Path $managedDir "UnityEngine.CoreModule.dll"),
    (Join-Path $managedDir "UnityEngine.UI.dll"),
    (Join-Path $managedDir "UnityEngine.UIModule.dll"),
    (Join-Path $managedDir "Unity.TextMeshPro.dll"),
    (Join-Path $managedDir "Assembly-CSharp.dll")
)

$refArgs = $references | ForEach-Object { "/r:`"$_`"" }

$args = @(
    "/target:library",
    "/out:`"$outputDll`"",
    "/optimize+",
    "/noconfig",
    "/nostdlib"
) + $refArgs + @("`"$sourceFile`"")

$cmd = "$csc " + ($args -join " ")
Write-Output "Running command: $cmd"

Invoke-Expression $cmd

if ($LASTEXITCODE -eq 0) {
    Write-Output "Compilation successful! Generated $outputDll"
} else {
    Write-Error "Compilation failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}
