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
    $checks = Join-Path $temporary 'Recovery'
    New-Item -ItemType Directory -Path $checks | Out-Null
    $recoverySource = [System.Security.SecurityElement]::Escape((Join-Path $repository 'Editor/Reporting/CaptureRecoveryTicket.cs'))
    $recoveryTests = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'CaptureRecoveryChecks.cs'))
    $checksProject = Join-Path $checks 'Recovery.csproj'
    [System.IO.File]::WriteAllText($checksProject, '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems><NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup><Compile Include="' + $recoverySource + '"/><Compile Include="' + $recoveryTests + '"/></ItemGroup></Project>')
    dotnet run --project $checksProject --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Capture recovery regression checks failed.' }
    $analysis = Join-Path $temporary 'Analysis'
    New-Item -ItemType Directory -Path $analysis | Out-Null
    $analysisSources = @('Editor/Reporting/SizeInventoryModel.cs', 'Editor/Reporting/SizeAnalysis.cs') | ForEach-Object { '<Compile Include="' + [System.Security.SecurityElement]::Escape((Join-Path $repository $_)) + '"/>' }
    $analysisTests = [System.Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'SizeAnalysisChecks.cs'))
    $analysisProject = Join-Path $analysis 'Analysis.csproj'
    [System.IO.File]::WriteAllText($analysisProject, '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems><NuGetAudit>false</NuGetAudit></PropertyGroup><ItemGroup>' + ($analysisSources -join '') + '<Compile Include="' + $analysisTests + '"/></ItemGroup></Project>')
    dotnet run --project $analysisProject --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'Size analysis regression checks failed.' }
} finally {
    $resolved = [System.IO.Path]::GetFullPath($temporary)
    $testRoot = [System.IO.Path]::GetFullPath($PSScriptRoot) + [System.IO.Path]::DirectorySeparatorChar
    if (-not $resolved.StartsWith($testRoot, [System.StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe cleanup path.' }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
