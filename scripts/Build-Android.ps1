param([switch]$Preview,[switch]$Offline)
$ErrorActionPreference = 'Stop'
$variant = if ($Preview) { 'preview' } else { 'debug' }
$taskVariant = if ($Preview) { 'Preview' } else { 'Debug' }
$projectRoot = Split-Path -Parent $PSScriptRoot
$appConfiguration = Get-Content -LiteralPath (Join-Path $projectRoot 'apps\android\app\build.gradle.kts') -Raw
$versionMatch = [regex]::Match($appConfiguration, 'versionName\s*=\s*"([0-9]+\.[0-9]+\.[0-9]+)"')
if (-not $versionMatch.Success) { throw 'Android application version missing or invalid.' }
$appVersion = $versionMatch.Groups[1].Value
$javaDir = Get-ChildItem -LiteralPath (Join-Path $projectRoot '.tools\java') -Directory | Where-Object { Test-Path (Join-Path $_.FullName 'bin\java.exe') } | Select-Object -First 1
if (-not $javaDir) { throw 'Project JDK missing. Use the standard SDK and Gradle wrapper described in docs/building.md.' }
$env:JAVA_HOME = $javaDir.FullName
$env:ANDROID_HOME = Join-Path $projectRoot '.tools\android-sdk'
$env:GRADLE_USER_HOME = Join-Path $projectRoot '.tools\gradle-cache'
$gradlePath = Join-Path $projectRoot '.tools\gradle\gradle-8.13\bin\gradle.bat'
if (-not (Test-Path -LiteralPath $gradlePath)) { throw 'Project Gradle 8.13 missing.' }
if (-not (Test-Path -LiteralPath (Join-Path $env:ANDROID_HOME 'platforms\android-36\android.jar'))) { throw 'Android SDK platform 36 missing.' }
$proxyArguments = @()
$proxySettings = Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Internet Settings' -ErrorAction SilentlyContinue
# Honor the existing Windows proxy for build downloads only. Never change system settings.
if ($proxySettings.ProxyEnable -eq 1 -and $proxySettings.ProxyServer -match '^([^:;/]+):(\d+)$') {
    $proxyArguments = @("-Dhttp.proxyHost=$($Matches[1])", "-Dhttp.proxyPort=$($Matches[2])", "-Dhttps.proxyHost=$($Matches[1])", "-Dhttps.proxyPort=$($Matches[2])")
}
Push-Location (Join-Path $projectRoot 'apps\android')
try {
    # Compile host tests with Gradle, run them directly below. Gradle's test-worker argfile
    # mishandles this workspace's Unicode path on this Windows/JDK combination.
    if ($Offline) { $proxyArguments += '--offline' }
    & $gradlePath @proxyArguments --no-daemon --console=plain ":app:assemble$taskVariant" ":app:lint$taskVariant" ":app:compile$($taskVariant)UnitTestKotlin"
    if ($LASTEXITCODE -ne 0) { throw 'Android build or lint failed.' }
    $dependencyCache = Join-Path $env:GRADLE_USER_HOME 'caches\modules-2\files-2.1'
    $junitJar = Get-ChildItem -LiteralPath (Join-Path $dependencyCache 'junit\junit\4.13.2') -Filter 'junit-4.13.2.jar' -File -Recurse | Select-Object -First 1
    $hamcrestJar = Get-ChildItem -LiteralPath (Join-Path $dependencyCache 'org.hamcrest\hamcrest-core\1.3') -Filter 'hamcrest-core-1.3.jar' -File -Recurse | Select-Object -First 1
    $kotlinJar = Get-ChildItem -LiteralPath (Join-Path $dependencyCache 'org.jetbrains.kotlin\kotlin-stdlib') -Filter 'kotlin-stdlib-*.jar' -File -Recurse | Sort-Object FullName -Descending | Select-Object -First 1
    $qrJar = Get-ChildItem -LiteralPath (Join-Path $dependencyCache 'com.google.zxing\core\3.5.4') -Filter 'core-3.5.4.jar' -File -Recurse | Select-Object -First 1
    if (-not $junitJar -or -not $hamcrestJar -or -not $kotlinJar -or -not $qrJar) { throw 'Host test runtime dependency missing.' }
    $testClasspath = @($junitJar.FullName, $hamcrestJar.FullName, $kotlinJar.FullName, $qrJar.FullName,
        (Join-Path $projectRoot "apps\android\app\build\tmp\kotlin-classes\$variant"),
        (Join-Path $projectRoot "apps\android\app\build\tmp\kotlin-classes\$($variant)UnitTest")) -join ';'
    $testClasses = @(Get-ChildItem -LiteralPath (Join-Path $projectRoot 'apps\android\app\src\test') -Recurse -File -Filter '*Test.kt' | ForEach-Object {
        $testSource = Get-Content -LiteralPath $_.FullName -Raw
        $packageMatch = [regex]::Match($testSource, '(?m)^package\s+([A-Za-z0-9_.]+)\s*$')
        if (-not $packageMatch.Success) { throw 'Host test package missing.' }
        $packageMatch.Groups[1].Value + '.' + $_.BaseName
    })
    if ($testClasses.Count -eq 0) { throw 'No Android host policy tests found.' }
    & (Join-Path $javaDir.FullName 'bin\java.exe') '-cp' $testClasspath 'org.junit.runner.JUnitCore' @testClasses
    if ($LASTEXITCODE -ne 0) { throw 'Android host policy tests failed.' }
    $apk = Join-Path $projectRoot "apps\android\app\build\outputs\apk\$variant\app-$variant.apk"
    $outputDirectory = Join-Path $projectRoot 'artifacts\android'
    New-Item -ItemType Directory -Force $outputDirectory | Out-Null
    $outName = if ($Preview) { "wanwei-android-$appVersion-preview.apk" } else { "wanwei-android-lab-$appVersion-debug.apk" }
    $signer = Join-Path $env:ANDROID_HOME 'build-tools\36.0.0\apksigner.bat'
    & $signer verify --verbose $apk
    if ($LASTEXITCODE -ne 0) { throw 'Android APK signature validation failed.' }
    Copy-Item -LiteralPath $apk -Destination (Join-Path $outputDirectory $outName)
    Get-FileHash -LiteralPath (Join-Path $outputDirectory $outName) -Algorithm SHA256
} finally { Pop-Location }
