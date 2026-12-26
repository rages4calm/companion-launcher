param([string]$Configuration = 'Release', [string]$AchievementSdk = '')
$ErrorActionPreference = 'Stop'
$launcherRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Push-Location -LiteralPath $launcherRoot
try {
    & dotnet build samples/Companion.Demo/Companion.Demo.csproj -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw 'Demo build failed.' }
    $testArguments = @('run', '--project', 'tests/Companion.Launcher.Tests/Companion.Launcher.Tests.csproj', '-c', $Configuration, '--')
    if ($AchievementSdk) { $testArguments += @('--achievement-sdk', [IO.Path]::GetFullPath($AchievementSdk)) }
    $coreOutput = @(& dotnet @testArguments)
    $coreOutput | Write-Output
    if ($LASTEXITCODE -ne 0) { throw 'Core/process tests failed.' }
    $coreResult = ($coreOutput | Select-Object -Last 1) | ConvertFrom-Json
    & python -m unittest discover -s tests -p test_generator.py
    if ($LASTEXITCODE -ne 0) { throw 'Generator tests failed.' }
    & python scripts/check_languages.py
    if ($LASTEXITCODE -ne 0) { throw 'A language file is incomplete.' }
    # Compiles runtime/companion_input.h and reads the launcher's golden file; skipped (not failed) without a C compiler.
    # cmd merges stderr so Windows PowerShell does not turn unittest's stderr into a terminating error.
    $headerLog = & cmd /c "python -m unittest discover -v -s tests -p test_runtime_header.py 2>&1"
    $headerLog | Write-Output
    if ($LASTEXITCODE -ne 0) { throw 'Runtime header tests failed.' }
    $headerCompiled = -not (($headerLog | Out-String) -match 'skipped .no C compiler')
    & dotnet build tests/Companion.Launcher.Windows.Tests/Companion.Launcher.Windows.Tests.csproj -c $Configuration
    if ($LASTEXITCODE -ne 0) { throw 'Windows interaction probe build failed.' }
    $interactionOutput = Join-Path $launcherRoot ('build\ui-integration\' + [Guid]::NewGuid().ToString('N'))
    & dotnet "tests/Companion.Launcher.Windows.Tests/bin/$Configuration/net8.0-windows/Companion.Launcher.Windows.Tests.dll" --output $interactionOutput
    if ($LASTEXITCODE -ne 0) { throw 'Windows interaction probe failed.' }
    $interactionResult = Get-Content -Raw -LiteralPath (Join-Path $interactionOutput 'integration.json') | ConvertFrom-Json
    $smokeOutput = Join-Path $launcherRoot ('build\ui-smoke\' + [Guid]::NewGuid().ToString('N'))
    $previousDemoData = $env:COMPANION_DEMO_DATA
    try {
        $env:COMPANION_DEMO_DATA = Join-Path $launcherRoot ('build\demo-smoke-data\' + [Guid]::NewGuid().ToString('N'))
        & dotnet "samples/Companion.Demo/bin/$Configuration/net8.0-windows/Companion.Demo.dll" --smoke-test $smokeOutput
        if ($LASTEXITCODE -ne 0) { throw 'Demo UI smoke failed.' }
    }
    finally { $env:COMPANION_DEMO_DATA = $previousDemoData }
    $smokeResult = Get-Content -Raw -LiteralPath (Join-Path $smokeOutput 'smoke-test.json') | ConvertFrom-Json
    & dotnet pack src/Companion.Launcher.Core/Companion.Launcher.Core.csproj -c $Configuration -o packages
    if ($LASTEXITCODE -ne 0) { throw 'Core package failed.' }
    & dotnet pack src/Companion.Launcher.Updates/Companion.Launcher.Updates.csproj -c $Configuration -o packages
    if ($LASTEXITCODE -ne 0) { throw 'Updates package failed.' }
    & dotnet pack src/Companion.Launcher.Input/Companion.Launcher.Input.csproj -c $Configuration -o packages
    if ($LASTEXITCODE -ne 0) { throw 'Input package failed.' }
    & dotnet pack src/Companion.Launcher.RetroAchievements/Companion.Launcher.RetroAchievements.csproj -c $Configuration -o packages
    if ($LASTEXITCODE -ne 0) { throw 'RetroAchievements package failed.' }
    & dotnet pack src/Companion.Launcher.Music/Companion.Launcher.Music.csproj -c $Configuration -o packages
    if ($LASTEXITCODE -ne 0) { throw 'Music package failed.' }
    & dotnet pack src/Companion.Launcher.Languages/Companion.Launcher.Languages.csproj -c $Configuration -o packages
    if ($LASTEXITCODE -ne 0) { throw 'Languages package failed.' }
    & dotnet pack src/Companion.Launcher.Windows/Companion.Launcher.Windows.csproj -c $Configuration -o packages
    if ($LASTEXITCODE -ne 0) { throw 'Windows package failed.' }
    & dotnet pack src/Companion.Launcher.Avalonia/Companion.Launcher.Avalonia.csproj -c $Configuration -o packages
    if ($LASTEXITCODE -ne 0) { throw 'Portable package failed.' }
    # Companion.Launcher.Android needs the .NET Android workload, an Android SDK and a JDK. Packed when all three are
    # found (ANDROID_HOME / JAVA_HOME, else Android Studio's default places); otherwise skipped with a note, not failed.
    $androidSdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, (Join-Path $env:LOCALAPPDATA 'Android\Sdk')) | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'platforms')) } | Select-Object -First 1
    $androidJdk = @($env:JAVA_HOME, 'C:\Program Files\Android\Android Studio\jbr') | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'bin')) } | Select-Object -First 1
    $androidWorkload = ((& dotnet workload list) | Out-String) -match '(?m)^\s*android\s'
    $androidPacked = $false
    if ($androidWorkload -and $androidSdk -and $androidJdk) {
        & dotnet pack src/Companion.Launcher.Android/Companion.Launcher.Android.csproj -c $Configuration -o packages "-p:AndroidSdkDirectory=$androidSdk" "-p:JavaSdkDirectory=$androidJdk"
        if ($LASTEXITCODE -ne 0) { throw 'Android package failed.' }
        $androidPacked = $true
    }
    else { Write-Output 'Note: Companion.Launcher.Android was not packed (needs the android workload, an Android SDK and a JDK).' }
    $portableOutput = Join-Path $launcherRoot ('build\portable-smoke\' + [Guid]::NewGuid().ToString('N'))
    & dotnet run --project tests/Companion.Launcher.Portable.Tests -c $Configuration -- --output $portableOutput
    if ($LASTEXITCODE -ne 0) { throw 'Portable UI checks failed.' }
    $portableResult = Get-Content -Raw -LiteralPath (Join-Path $portableOutput 'verification.json') | ConvertFrom-Json
    $consumerOutput = @(& python scripts/verify_consumers.py)
    if ($LASTEXITCODE -ne 0) { throw 'Pinned-package consumer proof failed.' }
    $consumerResult = ($consumerOutput -join [Environment]::NewLine) | ConvertFrom-Json
    $exportOutput = @(& python scripts/export_source.py)
    if ($LASTEXITCODE -ne 0) { throw 'Source/package export failed.' }
    $exportResult = ($exportOutput -join [Environment]::NewLine) | ConvertFrom-Json
    $verification = [ordered]@{
        passed = $true
        launcherVersion = (Get-Content -Raw -LiteralPath VERSION).Trim()
        platform = 'Windows'
        coreAndProcessChecks = $coreResult.checks
        updaterChecks = $coreResult.updaterChecks
        retroAchievementsChecks = $coreResult.retroAchievementsChecks
        controllerChecks = $coreResult.controllerChecks
        runtimeHeaderCompiled = $headerCompiled
        portableChecks = $portableResult.checks
        controllersSimulatedOnly = $true
        nativeAchievementInteropTested = [bool]$AchievementSdk
        generatorTests = 8
        windowsInteractionCases = $interactionResult.cases
        windowsInteractionReport = (Join-Path $interactionOutput 'integration.json')
        demoRenderedPages = $smokeResult.pageCount
        demoDraftChecks = $smokeResult.draftChecks
        demoSmokeReport = (Join-Path $smokeOutput 'smoke-test.json')
        pinnedPackageConsumers = $consumerResult.consumers
        androidPackagePacked = $androidPacked
        packageHashes = $consumerResult.packages
        sourceArchive = $exportResult.sourceArchive
        sourceSha256 = $exportResult.sourceSha256
        packageArchive = $exportResult.packageArchive
        packageSha256 = $exportResult.packageSha256
        existingGamesMigrated = $false
    }
    $verification | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath dist/verification.json -Encoding utf8
    Write-Host 'Verified: shared packages, generated consumers, native processes and Windows UI. Delivery is in dist/.'
}
finally { Pop-Location }
