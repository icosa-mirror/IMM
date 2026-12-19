# Run in PowerShell 7 from the repository root. Requires the Unity project's Bee response file.
param([string]$MSBuild = "MSBuild.exe", [string]$Libraries = "build/stroke-query/libs")
$ErrorActionPreference = 'Stop'
$folder = [IO.Path]::GetFullPath('build/stroke-query', $PWD.Path)
$libs = [IO.Path]::GetFullPath($Libraries, $PWD.Path)
$solution = (Resolve-Path code/projects/windows).Path + '\'
$project = (Resolve-Path code/appImmUnity/appImmUnity.vcxproj).Path
$hostProject = Join-Path (Split-Path $project) (".stroke-test-$([guid]::NewGuid()).vcxproj")
$source = [IO.File]::ReadAllText($project).Replace('src\main.cpp', 'tests\stroke_query_host.cpp')
$env:_CL_ = '/Z7'
function Build-StrokeTarget($file, $out, $extra) {
    & $MSBuild $file /t:Build /p:Configuration=Release /p:Platform=x64 "/p:SolutionDir=$solution" "/p:IntDir=$out\" "/p:OutDir=$out\" /p:PostBuildEventUseInBuild=false /v:quiet /nologo @extra
    if ($LASTEXITCODE) { throw "Build failed for $file" }
}
foreach ($lib in 'Core','Importer','Exporter','Player') {
    Build-StrokeTarget "code/libImm$lib/libImm$lib.vcxproj" "$libs\$lib" @()
    $source = $source.Replace(('../libImm'+$lib+'/bin/x64/$(Configuration)/'), "$libs\$lib\")
}
try {
    [IO.File]::WriteAllText($hostProject,$source)
    Build-StrokeTarget $hostProject "$folder\native" @('/p:TargetName=ImmUnityPlugin')
} finally {
    if (Test-Path -LiteralPath $hostProject) { Remove-Item -LiteralPath $hostProject }
}
$packages = "code/ImmUnitySampleProject/Packages"
foreach ($package in 'imm-unity','imm-stroke-reader') {
    Get-ChildItem "$packages/com.immersive-foundation.$package/Plugins/x86_64/*.dll" -Exclude ImmUnityPlugin.dll |
        Copy-Item -Destination "$folder/native"
}
$root=(Resolve-Path code/ImmUnitySampleProject).Path
$r=Get-Content (Get-ChildItem "$root/Library/Bee/artifacts/*EDbg.dag/ImmUnity.Runtime.rsp").FullName
$opts=[Microsoft.CodeAnalysis.CSharp.CSharpParseOptions]::Default.WithPreprocessorSymbols([string[]]($r -match '^-define:' -replace '^-define:',''|Sort-Object -Unique))
$refs=[Microsoft.CodeAnalysis.MetadataReference[]]@($r -match '^-r:' -replace '^-r:|"',''|Sort-Object -Unique|ForEach-Object {$f=[IO.Path]::GetFullPath($_,$root); if(Test-Path -LiteralPath $f){[Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($f)}})
$trees=[Microsoft.CodeAnalysis.SyntaxTree[]]@(Get-ChildItem "$root/Packages/com.immersive-foundation.imm-unity/Runtime" -Recurse -Filter *.cs | Where-Object {$_.Directory.Name -ne "URP"} | ForEach-Object {[Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($_.FullName),$opts,$_.Name)})
$co=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary).WithAllowUnsafe($true).WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release)
$c=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create("ImmUnity.Runtime",$trees,$refs,$co)
$stream = [IO.File]::Create("$folder/ImmUnity.Runtime.dll")
try {
    $result = $c.Emit($stream)
    if (!$result.Success) { throw ($result.Diagnostics | Where-Object Severity -eq Error | Out-String) }
} finally { $stream.Dispose() }
$core = ($refs | Where-Object Display -like '*\UnityEngine.CoreModule.dll' | Select-Object -First 1).Display
if (!$core) { throw 'Unity CoreModule reference missing' }
Copy-Item -LiteralPath $core -Destination $folder
Copy-Item -LiteralPath "$PSScriptRoot/StrokeQueryBenchmark.cs" -Destination $folder
@'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <Reference Include="ImmUnity.Runtime" HintPath="ImmUnity.Runtime.dll" />
    <Reference Include="UnityEngine.CoreModule" HintPath="UnityEngine.CoreModule.dll" />
  </ItemGroup>
</Project>
'@ | Set-Content "$folder/Bench.csproj"
dotnet build "$folder/Bench.csproj" -c Release
if ($LASTEXITCODE) { throw 'Benchmark compilation failed' }
$env:PATH = "$folder\native;$env:PATH"
$env:DOTNET_TieredCompilation = '0'
python "$PSScriptRoot/stroke_query_fixtures.py" "$folder/native"
if ($LASTEXITCODE) { throw 'Fixture generation failed' }
function Invoke-StrokeCheck {
    dotnet "$folder/bin/Release/net10.0/Bench.dll" @args
    if ($LASTEXITCODE) { throw "Stroke benchmark failed for $args" }
}
Invoke-StrokeCheck "$folder/native/1000.imm" --raw
foreach ($size in 1000,10000) {
    $file = "$folder/native/$size.imm"
    Invoke-StrokeCheck $file
    Invoke-StrokeCheck $file --check --unindexed
    Invoke-StrokeCheck $file --check
}
Invoke-StrokeCheck exampleImmFiles/sample1.imm
