# Builds DERELIKT VR and packs a release zip that players extract into the game folder.
#
#   powershell -ExecutionPolicy Bypass -File package.ps1
#
# Output: dist\DERELIKT-VR-<version>.zip, laid out relative to the game root:
#   winhttp.dll, doorstop_config.ini, .doorstop_version, dotnet\, BepInEx\core\   (BepInEx 6, unmodified)
#   BepInEx\patchers\DereliktVR\DereliktVR.InteropFix.dll                           (repairs Il2CppInterop output)
#   BepInEx\plugins\DereliktVR\DereliktVR.dll, openxr_loader.dll, notices, guns\ (VR gun models)
#   DereliktVR-README.txt
# Nothing generated per machine (interop, unity-libs, cache, config, logs) and no game files.

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$bepinexZip = Join-Path $root 'vendor\BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793+dbc82f0.zip'

[xml]$project = Get-Content (Join-Path $root 'src\DereliktVR.csproj')
$version = ($project.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { throw 'No <Version> in src\DereliktVR.csproj.' }
if (-not (Test-Path $bepinexZip)) { throw "Missing $bepinexZip" }

Write-Host "Building DERELIKT VR $version"
foreach ($csproj in 'patcher\DereliktVR.InteropFix.csproj', 'src\DereliktVR.csproj') {
    dotnet build (Join-Path $root $csproj) -c Release --nologo -v quiet
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $csproj" }
}

$stage = Join-Path $root 'dist\stage'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null

# BepInEx exactly as distributed, minus its changelog (players would confuse it with ours).
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory($bepinexZip, $stage)
Remove-Item (Join-Path $stage 'changelog.txt') -ErrorAction SilentlyContinue

$plugin = Join-Path $stage 'BepInEx\plugins\DereliktVR'
$patcher = Join-Path $stage 'BepInEx\patchers\DereliktVR'
New-Item -ItemType Directory -Force $plugin, $patcher | Out-Null
Copy-Item (Join-Path $root 'build\plugins\DereliktVR.dll') $plugin
Copy-Item (Join-Path $root 'native\openxr_loader.dll') $plugin
Copy-Item (Join-Path $root 'build\patchers\DereliktVR.InteropFix.dll') $patcher
Copy-Item (Join-Path $root 'release\THIRD-PARTY-NOTICES.txt') $plugin
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $plugin 'LICENSE.txt')
Get-ChildItem (Join-Path $root 'release\licenses') -File -ErrorAction SilentlyContinue | Copy-Item -Destination $plugin
Copy-Item (Join-Path $root 'release\README.txt') (Join-Path $stage 'DereliktVR-README.txt')
# Default VR settings (copied to BepInEx\config on first launch, never over a player's own),
# and BepInEx's own settings with its console window off.
Copy-Item (Join-Path $root 'release\derelikt.vr.defaults.cfg') $plugin
$bepinexConfig = Join-Path $stage 'BepInEx\config'
New-Item -ItemType Directory -Force $bepinexConfig | Out-Null
Copy-Item (Join-Path $root 'release\BepInEx.cfg') $bepinexConfig
# VR gun models (magazine sockets, separate clips), loaded from the plugin's guns folder.
$guns = Join-Path $plugin 'guns'
New-Item -ItemType Directory -Force $guns | Out-Null
Copy-Item (Join-Path $root 'release\guns\*') $guns

# Guard against shipping machine-specific or game files.
$forbidden = Get-ChildItem $stage -Recurse | Where-Object {
    ($_.FullName -match '\\BepInEx\\(interop|unity-libs|cache|config)\\' -and $_.Name -ne 'BepInEx.cfg') -or
    $_.Name -match '^(LogOutput|ErrorLog)\.log$|\.pdb$|^GameAssembly\.dll$|^global-metadata\.dat$'
}
if ($forbidden) { throw "Refusing to package: $($forbidden.FullName -join ', ')" }

$dist = Join-Path $root 'dist'
$zip = Join-Path $dist "DERELIKT-VR-$version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
# ZipFile.CreateFromDirectory on Windows PowerShell's .NET Framework writes entry names with
# backslashes, which some extractors turn into literal file names. Write '/' entries ourselves.
$archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($file in Get-ChildItem $stage -Recurse -File -Force) {
        $entry = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $entry, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally {
    $archive.Dispose()
}
Remove-Item $stage -Recurse -Force

$size = '{0:N1} MB' -f ((Get-Item $zip).Length / 1MB)
Write-Host "Wrote $zip ($size)"
