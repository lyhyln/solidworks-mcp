param (
    [string]$SolidWorksDir,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'bin')
)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler -PathType Leaf)) {throw 'The x64 .NET Framework C# compiler is required.'}
if (-not $SolidWorksDir) {
    $cls = [type]::GetTypeFromProgID('SldWorks.Application.32', $true).GUID.ToString('B')
    $prog = [Microsoft.Win32.Registry]::GetValue("HKEY_LOCAL_MACHINE\SOFTWARE\Classes\CLSID\$cls\LocalServer32",'',$null)
    if (-not $prog) {throw 'SOLIDWORKS 2024 not found. Supply -SolidWorksDir explicitly.'}
    $SolidWorksDir = Split-Path -Parent $prog.Trim('"')
}
$dir = Join-Path $SolidWorksDir 'api\redist'
$interop = Join-Path $dir 'SolidWorks.Interop.sldworks.dll'
$constants = Join-Path $dir 'SolidWorks.Interop.swconst.dll'
if ([Reflection.AssemblyName]::GetAssemblyName($interop).Version.Major -ne 32) {throw 'This release is intended for SOLIDWORKS 2024.'}
if (-not (Test-Path -LiteralPath $OutputDirectory)) {New-Item -ItemType Directory -Path $OutputDirectory | Out-Null}
$dest = Join-Path (Resolve-Path -LiteralPath $OutputDirectory).Path 'sw-local.exe'
if (Test-Path -LiteralPath $dest) {throw 'Destination exists. Use a new -OutputDirectory to keep the previous version.'}
$files = @('Kernel.cs','Features.cs','Parts.cs','Measure.cs','Files.cs','Steps.cs','Layout.cs','Server.cs','Actions.cs')
Push-Location -LiteralPath $PSScriptRoot
try {
    & $compiler /nologo /target:exe /platform:x64 /optimize+ /codepage:65001 /r:System.Core.dll /r:System.Web.Extensions.dll /r:System.Drawing.dll "/link:$interop" "/link:$constants" /resource:tools.json,tools.json "/out:$dest" @files
    if ($LASTEXITCODE -ne 0) {throw "Compiler exited with code $LASTEXITCODE"}
    Get-FileHash -Algorithm SHA256 -LiteralPath $dest | Format-List
} finally {
    Pop-Location
}
