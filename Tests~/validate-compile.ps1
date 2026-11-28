param([Parameter(Mandatory=$true)][string]$UnityEditor)
$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot -Parent
$temporary = Join-Path $PSScriptRoot ('.compile-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType Directory -Path $temporary | Out-Null
    $managed = Join-Path (Split-Path $UnityEditor -Parent) 'Data/Managed'
    $references = Get-ChildItem -LiteralPath $managed -Filter '*.dll' -Recurse |
        Where-Object { $_.Name -like 'UnityEditor*.dll' -or $_.Name -like 'UnityEngine*.dll' } |
        ForEach-Object { '<Reference Include="' + $_.BaseName + '"><HintPath>' + [System.Security.SecurityElement]::Escape($_.FullName) + '</HintPath></Reference>' }
    $source = [System.Security.SecurityElement]::Escape((Join-Path $repository 'Editor/**/*.cs'))
    $project = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems><GenerateAssemblyInfo>false</GenerateAssemblyInfo><NuGetAudit>false</NuGetAudit><NoWarn>MSB3277</NoWarn></PropertyGroup><ItemGroup><Compile Include="' + $source + '" />' + ($references -join '') + '</ItemGroup></Project>'
    $projectPath = Join-Path $temporary 'Validate.csproj'
    [System.IO.File]::WriteAllText($projectPath, $project)
    dotnet build $projectPath --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Unity assembly compilation failed.' }
} finally {
    $resolved = [System.IO.Path]::GetFullPath($temporary)
    $testRoot = [System.IO.Path]::GetFullPath($PSScriptRoot) + [System.IO.Path]::DirectorySeparatorChar
    if (-not $resolved.StartsWith($testRoot, [System.StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe cleanup path.' }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
