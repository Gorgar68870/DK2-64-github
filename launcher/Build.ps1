# Builds "DK2-64 Setup.exe" into ..\out from the sources of this repository.
# EngineDir: a folder holding the DK2-64 engine files (DK2-64-direct.exe, flame\Flame.dll, VC runtime, humans-ui).
# LevelFixArchive: the dk2levelfix.zip campaign fix archive. art\ (icon, background) is not part of the repository.
param(
    [Parameter(Mandatory = $true)][string]$EngineDir,
    [Parameter(Mandatory = $true)][string]$LevelFixArchive,
    [string]$OutDir = (Join-Path (Split-Path -Parent $PSScriptRoot) 'out')
)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) { throw "C# compiler not found: $csc" }
$build = Join-Path $here 'build'
if (Test-Path -LiteralPath $build) { Remove-Item -LiteralPath $build -Recurse -Force }
$payload = Join-Path $build 'payload'
$program = Join-Path $payload 'program'
New-Item -ItemType Directory -Force -Path $program, $OutDir | Out-Null
$warnings = New-Object System.Collections.Generic.List[string]

function Compile([string]$name, [string[]]$arguments) {
    $output = & $csc @arguments 2>&1 | ForEach-Object { "$_" }
    $code = $LASTEXITCODE
    foreach ($line in $output) {
        if ($line -match 'warning CS') { $warnings.Add("$name : $line") }
        Write-Output "  [$name] $line"
    }
    if ($code -ne 0) { throw "$name : compilation failed ($code)" }
}

# ---- 1. helper
$helperOut = Join-Path $program 'DK2-64\DK2Launcher.exe'
New-Item -ItemType Directory -Force -Path (Split-Path $helperOut) | Out-Null
$helperSources = @(Get-ChildItem -LiteralPath (Join-Path $here 'helper') -Filter '*.cs' | ForEach-Object FullName)
Compile 'helper' (@('/nologo', '/target:winexe', '/platform:x86', '/optimize+', '/codepage:65001', '/warn:4',
    "/out:$helperOut", '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.ServiceProcess.dll',
    '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll') + $helperSources)

# ---- 1b. NukemNet bridge
$nnSource = Join-Path (Split-Path -Parent $here) 'nukemnet\DK2NukemNet.cs'
if (-not (Test-Path -LiteralPath $nnSource)) { throw "NukemNet bridge source not found: $nnSource" }
Compile 'nukemnet-bridge' @('/nologo', '/target:winexe', '/platform:anycpu', '/warn:4', '/r:System.Windows.Forms.dll',
    "/out:$(Join-Path $program 'DK2-64\DK2NukemNet.exe')", $nnSource)

# ---- 2. overlay
$overlayOut = Join-Path $program 'overlay\DK2Overlay.exe'
New-Item -ItemType Directory -Force -Path (Split-Path $overlayOut) | Out-Null
Compile 'overlay' @('/nologo', '/target:winexe', '/platform:x86', '/optimize+', '/codepage:65001', '/warn:4',
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll', "/out:$overlayOut",
    (Join-Path $here 'overlay\DK2Overlay.cs'))
Copy-Item -LiteralPath (Join-Path $here 'overlay\bestiaire.json') -Destination (Join-Path $program 'overlay\bestiaire.json')

# ---- 3. engine from the user's current DK2-64
$flameSha = '727EBF1F277FF2DA102369E89D6D289094A65ADC4A6C364B1E3068FB5D61CA7B'
$engineFiles = @('DK2-64-direct.exe', 'flame\Flame.dll', 'MSVCP140.dll', 'VCRUNTIME140.dll', 'VCRUNTIME140_1.dll') + (0..5 | ForEach-Object { "humans-ui\$_.png" })
foreach ($f in $engineFiles) {
    $src = Join-Path $EngineDir $f
    if (-not (Test-Path -LiteralPath $src)) { throw "Engine file not found: $src" }
    $dst = Join-Path $program "DK2-64\$f"
    New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
    Copy-Item -LiteralPath $src -Destination $dst
}
if ((Get-FileHash -LiteralPath (Join-Path $program 'DK2-64\flame\Flame.dll')).Hash -ne $flameSha) { throw 'Flame.dll is not the build DK2-64 was made for.' }

# ---- 4. launcher art
$lanceur = Join-Path $program 'DK2-64\lanceur'
New-Item -ItemType Directory -Force -Path $lanceur | Out-Null
foreach ($f in 'dk2-64.ico', 'dk2-64-256.png', 'fond.jpg') {
    $src = Join-Path $here "art\$f"
    if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination $lanceur } elseif ($f -ne 'fond.jpg') { throw "Missing art: $src" }
}

# ---- 5. campaign level fixes
$levels = @('Level10Variables.kld', 'level11AVariables.kld', 'level11BVariables.kld', 'level11CVariables.kld', 'level12Variables.kld',
    'Level13Variables.kld', 'Level14Variables.kld', 'Level15aVariables.kld', 'level15bVariables.kld', 'level18Variables.kld',
    'Level19Variables.kld', 'Level20Variables.kld', 'level5Variables.kld', 'level7Variables.kld', 'Level9Variables.kld')
$levelDir = Join-Path $program 'flame\resources\LevelFixes\Data\editor\maps'
New-Item -ItemType Directory -Force -Path $levelDir | Out-Null
$py = @'
import pathlib, sys, zipfile
with zipfile.ZipFile(sys.argv[1]) as archive:
    for name in sys.argv[3:]:
        data = archive.read('Data/editor/maps/' + name)
        if not data:
            raise ValueError('empty ' + name)
        (pathlib.Path(sys.argv[2]) / name).write_bytes(data)
'@
& py.exe -3 -I -c $py $LevelFixArchive $levelDir $levels
if ($LASTEXITCODE -ne 0) { throw 'Level fix extraction failed.' }

# ---- 6. readme + settings templates
Copy-Item -LiteralPath (Join-Path $here 'assets\README DK2-64.txt') -Destination $program
Copy-Item -LiteralPath (Join-Path $here 'assets\defaults') -Destination (Join-Path $payload 'defaults') -Recurse

# ---- 7. payload manifest + zip
$manifest = Join-Path $OutDir 'payload-manifest.txt'
$lines = Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName | ForEach-Object {
    $rel = $_.FullName.Substring($payload.Length + 1)
    "{0}`t{1}`t{2}" -f $rel, $_.Length, (Get-FileHash -LiteralPath $_.FullName).Hash
}
[IO.File]::WriteAllLines($manifest, [string[]]$lines)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $build 'payload.zip'
[IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)

# ---- 8. the program
$sources = @(Get-ChildItem -LiteralPath (Join-Path $here 'src') -Filter '*.cs' | ForEach-Object FullName)
$nukem = Join-Path (Split-Path -Parent $here) 'nukemnet\NukemNetRegistration.cs'
if (Test-Path -LiteralPath $nukem) { $sources += $nukem; $nukemState = "real ($nukem)" }
else {
    $stub = Join-Path $build 'NukemNetStub.cs'
    Copy-Item -LiteralPath (Join-Path $here 'src\NukemNetStub.cs.txt') -Destination $stub
    $sources += $stub; $nukemState = 'stub (nukemnet\NukemNetRegistration.cs not found)'
}
$exe = Join-Path $OutDir 'DK2-64 Setup.exe'
$resources = @("/resource:$zip,payload.zip")
$fond = Join-Path $here 'art\fond.jpg'
if (Test-Path -LiteralPath $fond) { $resources += "/resource:$fond,fond.jpg" }
Compile 'setup' (@('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001', '/warn:4',
    '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.IO.Compression.dll', '/r:System.IO.Compression.FileSystem.dll',
    '/r:System.Web.Extensions.dll', '/r:System.ServiceProcess.dll', '/r:System.Core.dll',
    "/win32manifest:$(Join-Path $here 'assets\app.manifest')",
    "/win32icon:$(Join-Path $here 'art\dk2-64.ico')", "/out:$exe") + $resources + $sources)

$item = Get-Item -LiteralPath $exe
Write-Output ("Built {0} ({1:N1} MB), payload {2} files, NukemNet: {3}" -f $item.FullName, ($item.Length / 1MB), $lines.Count, $nukemState)
Write-Output ("Warnings: {0}" -f $warnings.Count)
foreach ($w in $warnings) { Write-Output "  $w" }
Remove-Item -LiteralPath $build -Recurse -Force
