# Builds the consumers of the packed Stunts package with the compilers that run on .NET Framework
# (csc.exe and vbc.exe of Visual Studio), then runs them. That host loads what an analyzer needs
# from the analyzer references only, so an assembly the package does not add fails every analyzer
# and the generator with CS8032, which is only a warning: this makes it an error.
# Requires Visual Studio's MSBuild and the packages in bin, as the rest of the acceptance projects.
# Arguments are passed to MSBuild, such as -p:VersionLabel=... in CI.

$ErrorActionPreference = 'Stop'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$msbuild = & $vswhere -latest -prerelease -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if (-not $msbuild) { throw 'Visual Studio MSBuild was not found.' }

# CompiledAot creates compile-time stunts, Dynamic and Dynamic.Basic have them off and only load the analyzers.
$projects = 'CompiledAot\CompiledAot.csproj', 'Dynamic\Dynamic.csproj', 'Dynamic.Basic\Dynamic.Basic.vbproj' |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$log = Join-Path ([System.IO.Path]::GetTempPath()) 'stunts-framework-compiler.log'

foreach ($project in $projects) {
    # BC42376 is CS8032 in Visual Basic. No compiler server: one that loaded the generator of an
    # earlier package of the same version keeps its assemblies, and a type initializer that failed.
    & $msbuild $project -restore -t:Rebuild -nologo "-flp:LogFile=$log;Verbosity=normal" `
        -p:RoslynCompilerType=Framework -p:UseSharedCompilation=false '-warnaserror:CS8032;BC42376' @args
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    # RoslynCompilerType=Framework is deprecated: fail when it no longer selects that compiler.
    $compilers = Select-String -Path $log -Pattern 'PathToTool=(.+)$' | ForEach-Object { $_.Matches[0].Groups[1].Value.Trim() } | Sort-Object -Unique
    $compilers | ForEach-Object { "$(Split-Path -Leaf $project): $_" }
    if (-not $compilers -or ($compilers | Where-Object { $_ -notmatch '\\Roslyn\\(csc|vbc)\.exe$' })) {
        throw "$project was not compiled by the .NET Framework compiler."
    }
}

& dotnet run --project $projects[0] --no-build -f net10.0
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

foreach ($project in $projects | Select-Object -Skip 1) {
    & dotnet test $project --no-build
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
