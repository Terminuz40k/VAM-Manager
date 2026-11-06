<#
.SYNOPSIS
    Compiles the VaM plugin against the VaM installed on this machine.

.DESCRIPTION
    The repo's compile check (tests/VarManager.Plugin.Compile) builds the plugin against small
    stand-ins for VaM's API, so it can run anywhere. This builds the same sources against VaM's
    own assemblies (<VaM>\VaM_Data\Managed), so a call to a VaM method that doesn't exist, or
    with the wrong arguments, fails here instead of in VaM. Nothing in VaM is changed: the build
    happens in a temp folder and only reads VaM's .dll files.

    It can't catch everything: VaM compiles with its own, older compiler, which has crashes of its
    own (docs/vam-plugin-compiler.md). The guard tests cover the known ones.

.EXAMPLE
    pwsh tools\check-plugin.ps1 -Vam "D:\VaM"
#>
param(
    [Parameter(Mandatory = $true)] [string] $Vam
)
$ErrorActionPreference = 'Stop'
$managed = Join-Path $Vam 'VaM_Data\Managed'
if (-not (Test-Path (Join-Path $managed 'Assembly-CSharp.dll'))) { throw "No VaM found at $Vam (expected $managed\Assembly-CSharp.dll)." }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$work = Join-Path ([System.IO.Path]::GetTempPath()) 'VarManagerPluginCheck'
New-Item -ItemType Directory -Force $work | Out-Null

# VaM's own mscorlib and Unity assemblies replace .NET's, so nothing from the SDK is referenced.
$project = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <LangVersion>7.3</LangVersion>
    <Nullable>disable</Nullable>
    <ImplicitUsings>disable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <DisableImplicitFrameworkReferences>true</DisableImplicitFrameworkReferences>
    <NoStdLib>true</NoStdLib>
    <NoConfig>true</NoConfig>
    <GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>
    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$root\src\VarManager.Plugin\**\*.cs" Exclude="$root\src\VarManager.Plugin\obj\**;$root\src\VarManager.Plugin\bin\**" />
    <Compile Include="$root\src\VarManager.Core\Shared\*.cs" Exclude="$root\src\VarManager.Core\Shared\AssemblyMarker.cs" />
    <Reference Include="$managed\*.dll" Exclude="$managed\netstandard.dll" Private="false" />
  </ItemGroup>
</Project>
"@
Set-Content -Path (Join-Path $work 'PluginCheck.csproj') -Value $project -Encoding UTF8
dotnet build (Join-Path $work 'PluginCheck.csproj') -nologo -v q -clp:NoSummary
if ($LASTEXITCODE -ne 0) { throw 'The plugin does not compile against this VaM. See the errors above.' }
'The plugin compiles against the VaM at ' + $Vam + '.'
