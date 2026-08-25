param()
$outCsproj = "<repo>/mcp-server\scripts\UnityAiTools.Editor.csproj"
$srcDir = "<unity-project>\Packages\com.aitools.unity-ai-tools\Editor"
$unityRoot = "C:\Program Files\Unity 2021.3.43f1\Editor\Data\Managed"
$njDll = "<unity-project>\Library\PackageCache\com.unity.nuget.newtonsoft-json@3.2.1\Runtime\Newtonsoft.Json.dll"
# 构建产物写到临时目录，绝不落在交付目录
$buildOut = Join-Path $env:TEMP "aitools-offline-build"

$files = Get-ChildItem -Path $srcDir -Recurse -Filter "*.cs" |
    Where-Object { $_.FullName -notlike "*\Tests\*" } |
    ForEach-Object { $_.FullName }

$refs = @(
    (Join-Path $unityRoot "UnityEngine\UnityEngine.dll"),
    (Join-Path $unityRoot "UnityEngine\UnityEngine.CoreModule.dll"),
    (Join-Path $unityRoot "UnityEngine\UnityEngine.PhysicsModule.dll"),
    (Join-Path $unityRoot "UnityEngine\UnityEngine.Physics2DModule.dll"),
    (Join-Path $unityRoot "UnityEngine\UnityEngine.InputLegacyModule.dll"),
    (Join-Path $unityRoot "UnityEngine\UnityEngine.ScreenCaptureModule.dll"),
    (Join-Path $unityRoot "UnityEngine\UnityEngine.ImageConversionModule.dll"),
    (Join-Path $unityRoot "UnityEngine\UnityEngine.UIElementsModule.dll"),
    (Join-Path $unityRoot "UnityEditor.dll"),
    $njDll
)
$refLines = $refs | ForEach-Object {
    $inc = [System.IO.Path]::GetFileNameWithoutExtension($_)
    "    <Reference Include=`"$inc`">`n      <HintPath>$_</HintPath>`n    </Reference>"
}
$fileLines = $files | ForEach-Object { "    <Compile Include=`"$_`" />" }

$content = @'
<?xml version="1.0" encoding="utf-8"?>
<Project ToolsVersion="4.0" DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <PropertyGroup>
    <Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration>
    <Platform Condition=" '$(Platform)' == '' ">AnyCPU</Platform>
    <RootNamespace>UnityAiTools</RootNamespace>
    <ProjectGuid>{A1A10A01-1111-2222-3333-444455556666}</ProjectGuid>
    <OutputType>Library</OutputType>
    <AssemblyName>UnityAiTools.Editor</AssemblyName>
    <TargetFrameworkVersion>v4.7.1</TargetFrameworkVersion>
    <OutputPath>D:\tmp-aitools-offline-build\bin\</OutputPath>
    <BaseIntermediateOutputPath>D:\tmp-aitools-offline-build\obj\</BaseIntermediateOutputPath>
    <DefineConstants>UNITY_EDITOR;UNITY_2021_3;UNITY_2021;UNITY_2021_3_43;UNITY_EDITOR_WIN;UNITY_STANDALONE_WIN;UNITY_STANDALONE;NET_4_6</DefineConstants>
    <LangVersion>9.0</LangVersion>
    <NoWarn>0169;USG0001;CS0414;CS0649</NoWarn>
  </PropertyGroup>
  <ItemGroup>
'@ + ($refLines -join "`n") + @'
    <Reference Include="System.Core" />
    <Reference Include="System" />
  </ItemGroup>
  <ItemGroup>
'@ + ($fileLines -join "`n") + @'
  </ItemGroup>
  <Import Project="$(MSBuildToolsPath)\Microsoft.CSharp.targets" />
</Project>
'@

Set-Content -Path $outCsproj -Value $content -Encoding UTF8
Write-Host "generated: $outCsproj  files=$($files.Count) refs=$($refs.Count)"
