# Puts the Visual C++ runtime next to Lapsus.exe: onnxruntime, whisper.cpp and llama.cpp all need it, and a
# clean Windows does not have it. App-local rather than vpk's --framework, whose installer asks for admin.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Rid,
    [Parameter(Mandatory)][string]$Destination
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$arch = $Rid -replace '^win-', ''
# VcRuntime.cs loads the same list.
$names = @('vcruntime140.dll', 'msvcp140.dll', 'msvcp140_1.dll', 'vcomp140.dll')
if ($arch -eq 'x64') { $names += 'vcruntime140_1.dll' }

$redist = @($env:ProgramFiles, ${env:ProgramFiles(x86)}) |
    ForEach-Object { Join-Path $_ "Microsoft Visual Studio\*\*\VC\Redist\MSVC\*\$arch\Microsoft.VC*.CRT\msvcp140.dll" } |
    Get-Item -ErrorAction SilentlyContinue |
    Sort-Object { [version]$_.VersionInfo.FileVersionRaw } -Descending |
    Select-Object -First 1
if (-not $redist) {
    throw "No Visual C++ redistributable files for $arch. Install Visual Studio or its Build Tools with the C++ $arch build tools."
}

$archDir = $redist.Directory.Parent.FullName
foreach ($name in $names) {
    $file = Get-Item (Join-Path $archDir "Microsoft.VC*\$name") | Select-Object -First 1
    if (-not $file) { throw "$name is missing from $archDir" }
    Copy-Item $file.FullName $Destination
}
Write-Host "==> Visual C++ runtime $($redist.VersionInfo.FileVersion) ($arch)"
