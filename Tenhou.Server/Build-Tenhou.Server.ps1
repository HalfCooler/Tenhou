[CmdletBinding(PositionalBinding = $false)]
param(
    [ValidateSet('Release', 'Debug')][string]$Configuration = 'Release',
    [switch]$Clean, [switch]$Tests, [switch]$Publish,
    [switch]$NativeReference,
    [switch]$Fresh,
    [string]$CMake = '',
    [string]$VsDevCmd = '',
    [string]$DotNet = ''
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../scripts/Build.Common.ps1')
if ($Clean) { Remove-TenhouBuildOutput $PSScriptRoot; return }
$DotNet = Resolve-TenhouExecutable $DotNet 'dotnet'
$project = Join-Path $PSScriptRoot 'Tenhou.Server.csproj'
if ($Publish) {
    if ($Tests) { throw 'Tests cannot be published.' }
    & $DotNet publish $project -c $Configuration --nologo -o "$PSScriptRoot/../build/publish/Tenhou.Server"
    if ($LASTEXITCODE) { throw "Server publish failed: $LASTEXITCODE" }
    return
}
& $DotNet build $project -c $Configuration --nologo "-p:BuildTests=$($Tests.IsPresent)"
if ($LASTEXITCODE) { throw "Server build failed: $LASTEXITCODE" }
$folder = if ($Tests) { 'bin/Tests' } else { 'bin' }
$output = Join-Path $PSScriptRoot "$folder/$Configuration/net11.0"
if ($NativeReference) {
    Invoke-TenhouNativeBuild -SourceDirectory (Join-Path $PSScriptRoot '../Tenhou.Client.Windows') `
        -BuildDirectory (Join-Path $PSScriptRoot "obj/native/$Configuration") `
        -OutputDirectory $output `
        -Configuration $Configuration -Target tenhou_rule_oracle -CMake $CMake -VsDevCmd $VsDevCmd -Fresh:$Fresh
}
Copy-TenhouBuildOutput $PSScriptRoot $output -Tests:$Tests
