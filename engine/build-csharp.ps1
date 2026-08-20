[CmdletBinding()]
param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipTests
)

$ErrorActionPreference = "Stop"
$engineRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$sourceRoot = Join-Path $engineRoot "KayChess"
$testRoot = Join-Path $engineRoot "KayChess.Tests"
$outputRoot = Join-Path $engineRoot "build-csharp"
New-Item -ItemType Directory -Force -Path $outputRoot | Out-Null

$sdks = @(& dotnet --list-sdks 2>$null)
if ($sdks.Count -gt 0) {
    $engineProject = Join-Path $sourceRoot "KayChess.csproj"
    $testProject = Join-Path $testRoot "KayChess.Tests.csproj"
    & dotnet build $engineProject --configuration $Configuration --output $outputRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if (-not $SkipTests) {
        & dotnet run --project $testProject --configuration $Configuration
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        $engineOutput = Join-Path $outputRoot "Kay.exe"
        $uciOutput = @("uci", "setoption name Threads value 2", "isready", "position startpos", "go depth 2", "stop", "quit") | & $engineOutput
        if (-not ($uciOutput -contains "uciok")) { throw "UCI smoke test did not receive uciok" }
        if (-not ($uciOutput -contains "readyok")) { throw "UCI smoke test did not receive readyok" }
        if (-not ($uciOutput -match "^bestmove [a-h][1-8][a-h][1-8][qrbn]?$")) { throw "UCI smoke test did not receive a legal bestmove token" }
        Write-Host "PASS UciHandshakeAndSearch"
    }
    Write-Host "Built $(Join-Path $outputRoot 'Kay.exe') with .NET SDK"
    exit 0
}

$compiler = Get-Command csc.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $compiler) {
    $vswhere = "C:\Program Files (x86)\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path -LiteralPath $vswhere) {
        $visualStudio = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
        if ($visualStudio) {
            $candidate = Join-Path $visualStudio "MSBuild\Current\Bin\Roslyn\csc.exe"
            if (Test-Path -LiteralPath $candidate) {
                $compiler = $candidate
            }
        }
    }
}

$engineSources = @(Get-ChildItem -LiteralPath $sourceRoot -Recurse -Filter "*.cs" |
    Select-Object -ExpandProperty FullName |
    Sort-Object)
if ($compiler) {
    $optimization = if ($Configuration -eq "Release") { "/optimize+" } else { "/optimize-" }
    $debugging = if ($Configuration -eq "Release") { "/debug:pdbonly" } else { "/debug:full" }
    $determinism = @("/deterministic+", "/pathmap:$engineRoot=/_/engine")
    $vectorAssembly = Join-Path (Split-Path -Parent (Split-Path -Parent $compiler)) "System.Numerics.Vectors.dll"
    if (-not (Test-Path -LiteralPath $vectorAssembly)) {
        throw "System.Numerics.Vectors.dll was not found beside the Visual Studio build tools"
    }
    $portableReferences = @(
        "/reference:$vectorAssembly"
    )
    $engineOutput = Join-Path $outputRoot "Kay.exe"
    $engineArguments = @(
        "/nologo", "/target:exe", "/platform:x64", "/langversion:latest", "/unsafe+",
        $optimization, $debugging, "/checked-", "/main:KayChess.Program",
        "/out:$engineOutput"
    ) + $determinism + $portableReferences + $engineSources
    & $compiler @engineArguments
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    Copy-Item -LiteralPath $vectorAssembly -Destination (Join-Path $outputRoot "System.Numerics.Vectors.dll") -Force

    if (-not $SkipTests) {
        $testOutput = Join-Path $outputRoot "Kay.Tests.exe"
        $testSources = @(Get-ChildItem -LiteralPath $testRoot -Recurse -Filter "*.cs" |
            Select-Object -ExpandProperty FullName |
            Sort-Object)
        $testArguments = @(
            "/nologo", "/target:exe", "/platform:x64", "/langversion:latest", "/unsafe+",
            $optimization, $debugging, "/checked-", "/main:KayChess.Tests.Program",
            "/out:$testOutput"
        ) + $determinism + $portableReferences + $engineSources + $testSources
        & $compiler @testArguments
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        & $testOutput
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        $uciOutput = @("uci", "setoption name Threads value 2", "isready", "position startpos", "go depth 2", "stop", "quit") | & $engineOutput
        if (-not ($uciOutput -contains "uciok")) { throw "UCI smoke test did not receive uciok" }
        if (-not ($uciOutput -contains "readyok")) { throw "UCI smoke test did not receive readyok" }
        if (-not ($uciOutput -match "^bestmove [a-h][1-8][a-h][1-8][qrbn]?$")) { throw "UCI smoke test did not receive a legal bestmove token" }
        Write-Host "PASS UciHandshakeAndSearch"
    }

    # Visual Studio's compiler can still validate the real .NET 8/BMI2 code path
    # when only a runtime (and not the SDK) is installed. These are build outputs,
    # kept alongside the portable fallback executable.
    $net8Root = "C:\Program Files\dotnet\shared\Microsoft.NETCore.App"
    $net8Runtime = Get-ChildItem -LiteralPath $net8Root -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like "8.*" } |
        Sort-Object { [version]$_.Name } -Descending |
        Select-Object -First 1
    $dotnetHost = Get-Command dotnet.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
    if ($net8Runtime -and $dotnetHost) {
        $net8References = @(Get-ChildItem -LiteralPath $net8Runtime.FullName -Filter "*.dll" |
            Where-Object {
                try {
                    [void][System.Reflection.AssemblyName]::GetAssemblyName($_.FullName)
                    $true
                }
                catch {
                    $false
                }
            } |
            Sort-Object FullName |
            ForEach-Object { "/reference:$($_.FullName)" })
        $net8EngineOutput = Join-Path $outputRoot "Kay.Net8.dll"
        $net8EngineArguments = @(
            "/nologo", "/noconfig", "/nostdlib+", "/target:exe", "/platform:x64", "/langversion:latest", "/unsafe+",
            "/define:NET8_0_OR_GREATER", $optimization, $debugging, "/checked-", "/main:KayChess.Program",
            "/out:$net8EngineOutput"
        ) + $determinism + $net8References + $engineSources
        & $compiler @net8EngineArguments
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

        $runtimeConfiguration = @{
            runtimeOptions = @{
                tfm = "net8.0"
                framework = @{ name = "Microsoft.NETCore.App"; version = "8.0.0" }
            }
        } | ConvertTo-Json -Depth 4
        [System.IO.File]::WriteAllText(
            (Join-Path $outputRoot "Kay.Net8.runtimeconfig.json"),
            $runtimeConfiguration,
            [System.Text.UTF8Encoding]::new($false))

        if (-not $SkipTests) {
            $net8TestOutput = Join-Path $outputRoot "Kay.Tests.Net8.dll"
            $net8TestArguments = @(
                "/nologo", "/noconfig", "/nostdlib+", "/target:exe", "/platform:x64", "/langversion:latest", "/unsafe+",
                "/define:NET8_0_OR_GREATER", $optimization, $debugging, "/checked-", "/main:KayChess.Tests.Program",
                "/out:$net8TestOutput"
            ) + $determinism + $net8References + $engineSources + $testSources
            & $compiler @net8TestArguments
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            [System.IO.File]::WriteAllText(
                (Join-Path $outputRoot "Kay.Tests.Net8.runtimeconfig.json"),
                $runtimeConfiguration,
                [System.Text.UTF8Encoding]::new($false))
            & $dotnetHost $net8TestOutput
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            Write-Host "PASS Net8RuntimeAndBmi2Path"
        }
    }

    Write-Host "Built $engineOutput"
    exit 0
}

throw "No C# compiler or .NET SDK was found. Install the .NET 8 SDK or Visual Studio Build Tools with Roslyn."
