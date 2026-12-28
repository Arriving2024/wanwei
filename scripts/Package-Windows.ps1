param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
& (Join-Path $PSScriptRoot 'Initialize-Toolchain.ps1')
$dotnetPath = Join-Path $projectRoot '.tools\dotnet\dotnet.exe'
$projectPath = Join-Path $projectRoot 'apps\windows\Wanwei.Windows.csproj'
[xml]$projectXml = Get-Content -LiteralPath $projectPath -Raw
$version = [string]$projectXml.Project.PropertyGroup.Version
$packageName = "wanwei-windows-$version-win-x64"
$runId = (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$runRoot = Join-Path $projectRoot "artifacts\packages\$runId"
$packageRoot = Join-Path $runRoot $packageName
$buildRoot = Join-Path $runRoot 'build-evidence'
New-Item -ItemType Directory -Path $packageRoot, $buildRoot | Out-Null
$runtimeLock = Join-Path $buildRoot 'packages.win-x64.lock.json'
$originalLock = Join-Path $projectRoot 'apps\windows\packages.lock.json'
$originalLockHash = (Get-FileHash -LiteralPath $originalLock -Algorithm SHA256).Hash
Copy-Item -LiteralPath $originalLock -Destination $runtimeLock

Push-Location $projectRoot
try {
    & $dotnetPath restore $projectPath --locked-mode *> (Join-Path $buildRoot 'restore.log')
    if ($LASTEXITCODE -ne 0) { throw "Locked restore failed. See $buildRoot\restore.log" }
    & $dotnetPath publish $projectPath -c Release -r win-x64 --self-contained true -o $packageRoot `
        '-p:PublishSingleFile=false' '-p:PublishTrimmed=false' '-p:DebugType=None' '-p:DebugSymbols=false' `
        "-p:NuGetLockFilePath=$runtimeLock" '-p:RestoreLockedMode=false' *> (Join-Path $buildRoot 'publish.log')
    if ($LASTEXITCODE -ne 0) { throw "Publish failed. See $buildRoot\publish.log" }
} finally { Pop-Location }
if ((Get-FileHash -LiteralPath $originalLock -Algorithm SHA256).Hash -ne $originalLockHash) {
    throw 'Publishing unexpectedly changed the source package lock file.'
}

# Read the exact restored package versions, rather than copying SDK-wide notices
# and implying that they describe the smaller application runtime distribution.
$assets = Get-Content -LiteralPath (Join-Path $projectRoot 'apps\windows\obj\project.assets.json') -Raw | ConvertFrom-Json
$packageCache = [string]$assets.project.restore.packagesPath
$packageRecords = @()
$downloadPackages = @($assets.project.frameworks.PSObject.Properties | ForEach-Object { $_.Value.downloadDependencies })
foreach ($dependency in $downloadPackages) {
    if ($dependency.name -notmatch '^Microsoft\.(NETCore\.App\.Runtime\.win-x64|AspNetCore\.App\.Runtime\.win-x64|WindowsDesktop\.App\.Runtime\.win-x64|Windows\.SDK\.NET\.Ref)$') { continue }
    $dependencyVersion = ([regex]::Match([string]$dependency.version, '[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?')).Value
    $dependencyPath = Join-Path $packageCache ($dependency.name.ToLowerInvariant() + '\' + $dependencyVersion)
    if (-not (Test-Path -LiteralPath $dependencyPath)) { throw "Missing restored package: $($dependency.name) $dependencyVersion" }
    $noticeRoot = Join-Path $packageRoot ("licenses\" + $dependency.name + '\' + $dependencyVersion)
    New-Item -ItemType Directory -Path $noticeRoot -Force | Out-Null
    $noticeFiles = @(Get-ChildItem -LiteralPath $dependencyPath -Recurse -File | Where-Object {
        $_.Name -match '(?i)(license|notice)' -or $_.Extension -eq '.nuspec'
    })
    foreach ($noticeFile in $noticeFiles) {
        $relative = $noticeFile.FullName.Substring($dependencyPath.Length).TrimStart('\')
        $destination = Join-Path $noticeRoot $relative
        New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
        Copy-Item -LiteralPath $noticeFile.FullName -Destination $destination
    }
    if ($dependency.name -ne 'Microsoft.Windows.SDK.NET.Ref' -and -not ($noticeFiles.Name -match '(?i)license')) {
        throw "The runtime package has no license file: $($dependency.name)"
    }
    $packageRecords += [pscustomobject]@{ name=$dependency.name; version=$dependencyVersion; bundledNoticeFiles=$noticeFiles.Count }
}
foreach ($requiredPackage in @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.AspNetCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64', 'Microsoft.Windows.SDK.NET.Ref')) {
    if ($requiredPackage -notin $packageRecords.name) { throw "No package provenance found for $requiredPackage" }
}

# Match the exact dependency locked for the Windows QR renderer.
$qrVersion = $assets.libraries.PSObject.Properties.Name | Where-Object { $_ -match '^QRCoder/[0-9.]+$' }
if ($qrVersion -ne 'QRCoder/1.8.0' -or -not (Test-Path (Join-Path $packageRoot 'QRCoder.dll'))) { throw 'Expected locked QRCoder 1.8.0 and runtime assembly.' }
$qrDest = New-Item -ItemType Directory -Path (Join-Path $packageRoot 'licenses\QRCoder\1.8.0') -Force
Copy-Item -LiteralPath (Join-Path $packageCache 'qrcoder\1.8.0\LICENSE.txt') -Destination $qrDest.FullName
$packageRecords += [pscustomobject]@{ name='QRCoder'; version='1.8.0'; bundledNoticeFiles=1 }

# The Windows SDK targeting package supplies its license as a URL in its nuspec.
# Save the official response, plus the CsWinRT MIT notice for WinRT.Runtime.dll.
$sdkNotice = Join-Path $packageRoot 'licenses\windows-sdk'
New-Item -ItemType Directory -Path $sdkNotice | Out-Null
$winRtProductVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $packageRoot 'WinRT.Runtime.dll')).ProductVersion
if ($winRtProductVersion -notmatch '\+([a-f0-9]{40})$') { throw 'WinRT.Runtime.dll has no source commit in its product version; review its license source before packaging.' }
$csWinRtCommit = $Matches[1]
$licenseSources = @(
    @{ url='https://aka.ms/WinSDKLicenseURL'; file='Windows-SDK-license.rtf' },
    @{ url="https://raw.githubusercontent.com/microsoft/CsWinRT/$csWinRtCommit/LICENSE"; file='CsWinRT-LICENSE.txt' }
)
$sourceRecords = @()
foreach ($source in $licenseSources) {
    $destination = Join-Path $sdkNotice $source.file
    # The SDK URL returns application/octet-stream with an RTF body. Save the
    # raw response so PowerShell cannot stringify a byte array into numbers.
    Invoke-WebRequest -Uri $source.url -UseBasicParsing -OutFile $destination
    if ((Get-Item -LiteralPath $destination).Length -lt 500) { throw "License response unexpectedly short: $($source.url)" }
    if ($source.file.EndsWith('.rtf') -and (Get-Content -LiteralPath $destination -Raw) -notmatch '^\{\\rtf') {
        throw 'The Windows SDK license response is no longer the expected RTF document.'
    }
    $sourceRecords += [pscustomobject]@{ url=$source.url; savedAs=('licenses/windows-sdk/' + $source.file); sha256=(Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash }
}

$upstreamLicense = Join-Path $packageRoot 'licenses\windows-wifidirect'
New-Item -ItemType Directory -Path $upstreamLicense | Out-Null
Copy-Item -LiteralPath (Join-Path $projectRoot 'references\upstream\windows-wifidirect\LICENSE') -Destination $upstreamLicense
Copy-Item -LiteralPath (Join-Path $projectRoot 'references\upstream\windows-wifidirect\source-manifest.json') -Destination $upstreamLicense
Copy-Item -LiteralPath (Join-Path $projectRoot 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $packageRoot 'SOURCE-THIRD-PARTY-NOTICES.md')
if (-not (Test-Path -LiteralPath (Join-Path $projectRoot 'LICENSE'))) { throw 'Project LICENSE is required before distributing the package.' }
Copy-Item -LiteralPath (Join-Path $projectRoot 'LICENSE') -Destination $packageRoot
if (Test-Path -LiteralPath (Join-Path $projectRoot 'NOTICE')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot 'NOTICE') -Destination $packageRoot
}

$readme = @"
万维 $version · Windows 便携预览版 · win-x64

完整解压后双击 Wanwei.Windows.exe。请保留同目录下的运行时和资源，建议在 Windows 11 x64 上试用。
本地预览版未签名。先核验来源和文件摘要，遇到安全警告请勿关闭系统防护。

附近收发
  1. 在安卓万维选一个不敏感的文件发送，或点「让对方发给我」。手机建立带密码的临时 Wi-Fi。
  2. 在电脑打开收发页。手机开启附近发现后可尝试扫描，或者手填本次网络名、密码、端口、收发码。
  3. 核对手机上的方向和文件信息，再接受本次请求。收到后选位置保存。一次一份，支持多 GiB 文件，需确认手机暂存和另存位置的可用空间。
  4. 结束时留意电脑网络状态。程序会尝试恢复原连接，若你已换到其他网络会优先保留它。
临时网络可能中断当前上网和远程控制，请在设备旁操作。手机请保持前台，退出前先保存收到的文件。
该通道是局域 HTTP，未提供应用层端到端加密。只与可信设备试传无敏感信息的文件，不要转发二维码、密码或收发码。
对方也可按手机上给出的顺序扫码，使用浏览器收发。蓝牙只辅助发现，系统能力因机型而异。

让对方扫码
  在主页选择「让对方扫码」。可由电脑开临时 Wi-Fi，iPhone、iPad、安卓或另一台电脑用相机和浏览器加入。
  必须启用无线功能。由系统决定能否建网。此项为实验入口，连接或防火墙受限时请直接结束，勿关闭防火墙。
  5 分钟内确认，收发有进度时自动续时。停止后有未保存文件，请先另存再关闭。
  大文件由浏览器下载管理器直接处理。另存时需要足够空间，FAT32 单文件上限不足 4 GiB。

投屏与无线诊断
  没有手机时，点「开始投屏」→「本机试投」。记住投屏码，打开本机观看页，输入 8 位数字查看动态测试图。不会打开 Wi-Fi 或采集桌面。
  点「开始投屏」先试动态测试图，再选非敏感窗口，接收端扫码并输入投屏码。使用临时网内 HTTP 与 WebSocket。
  双方确认后开始，只传画面，不传声音。投屏接收页支持停止和清屏。请勿用作敏感或私密内容展示。
  检查链路页显示系统报告的无线状态。双频热点和 MLO 多链路分别验证。

消息
  离线示例不会发出真实消息。连接个人 Beeper Desktop 时仅访问本机回环接口，令牌只用于本次会话。
  真实发送前请核对目标和内容。接口受理后仍需在原平台确认送达。未启用云端代管。

直连实验室
  从主页或用 --lab 打开。原有的 Wi-Fi Direct 与临时网络认证实验限于固定 1 MiB 合成文件。
  若要求不断网，出现断开 WLAN 的系统提示时请拒绝。当前未验证原生 AirDrop、Wi-Fi 7 聚合和真实手机投屏。

LICENSE 为项目许可。SOURCE-THIRD-PARTY-NOTICES.md 记录来源。随包依赖许可在 licenses 目录，
依赖清单见 DEPENDENCIES.json，逐文件校验值见 FILES-SHA256.json。
"@
[IO.File]::WriteAllText((Join-Path $packageRoot '使用说明.txt'), $readme, [Text.UTF8Encoding]::new($true))
$runtimeConfig = Get-Content -LiteralPath (Join-Path $packageRoot 'Wanwei.Windows.runtimeconfig.json') -Raw | ConvertFrom-Json
if ($runtimeConfig.runtimeOptions.framework -or $runtimeConfig.runtimeOptions.frameworks) { throw 'The output is framework-dependent, not self-contained.' }
foreach ($requiredFile in @('Wanwei.Windows.exe', 'Wanwei.Windows.dll', 'coreclr.dll', 'hostfxr.dll', 'hostpolicy.dll', 'PresentationFramework.dll', 'WinRT.Runtime.dll', 'Microsoft.Windows.SDK.NET.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $packageRoot $requiredFile))) { throw "Missing required file: $requiredFile" }
}
$dependencyManifest = [ordered]@{
    generatedAtUtc=[DateTime]::UtcNow.ToString('o'); appVersion=$version; runtimeIdentifier='win-x64'; selfContained=$true
    includedFrameworks=$runtimeConfig.runtimeOptions.includedFrameworks; restoredPackages=$packageRecords; extraLicenseSources=$sourceRecords
    winRtProductVersion=$winRtProductVersion; csWinRtSourceCommit=$csWinRtCommit
    microsoftSampleCommit='4eb2fcb499c5bc549e918920cfd2b64396a650d9'
}
$dependencyManifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $packageRoot 'DEPENDENCIES.json') -Encoding UTF8
$fileManifest = @(Get-ChildItem -LiteralPath $packageRoot -Recurse -File | Sort-Object FullName | ForEach-Object {
    [pscustomobject]@{ path=$_.FullName.Substring($packageRoot.Length).TrimStart('\').Replace('\','/'); bytes=$_.Length; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
})
$fileManifest | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $packageRoot 'FILES-SHA256.json') -Encoding UTF8

$zipPath = Join-Path $runRoot ($packageName + '.zip')
Compress-Archive -LiteralPath $packageRoot -DestinationPath $zipPath -CompressionLevel Optimal
$verificationRoot = Join-Path $runRoot 'unpacked-verification'
Expand-Archive -LiteralPath $zipPath -DestinationPath $verificationRoot
$unpackedRoot = Join-Path $verificationRoot $packageName
foreach ($entry in $fileManifest) {
    if ((Get-FileHash -LiteralPath (Join-Path $unpackedRoot $entry.path) -Algorithm SHA256).Hash -ne $entry.sha256) { throw "ZIP verification failed for $($entry.path)" }
}

# Run local checks, including bounded loopback TLS/fixture checks. They do not
# start wireless discovery, advertisements, pairing, a GUI, or device transfers.
# Use the extracted EXE.
$tracePath = Join-Path $buildRoot 'self-test-host-trace.txt'
$startInfo = New-Object Diagnostics.ProcessStartInfo
$startInfo.FileName = Join-Path $unpackedRoot 'Wanwei.Windows.exe'
$startInfo.Arguments = '--self-test'
$startInfo.WorkingDirectory = $unpackedRoot
$startInfo.UseShellExecute = $false
$startInfo.CreateNoWindow = $true
$startInfo.RedirectStandardOutput = $true
$startInfo.RedirectStandardError = $true
$emptyRuntime = Join-Path $buildRoot 'empty-runtime'
New-Item -ItemType Directory -Path $emptyRuntime | Out-Null
$startInfo.EnvironmentVariables['DOTNET_ROOT'] = $emptyRuntime
$startInfo.EnvironmentVariables['DOTNET_ROOT_X64'] = $emptyRuntime
$startInfo.EnvironmentVariables['DOTNET_MULTILEVEL_LOOKUP'] = '0'
$startInfo.EnvironmentVariables['DOTNET_HOST_TRACE'] = '1'
$startInfo.EnvironmentVariables['DOTNET_HOST_TRACEFILE'] = $tracePath
$process = New-Object Diagnostics.Process
$process.StartInfo = $startInfo
[void]$process.Start()
$stdoutTask = $process.StandardOutput.ReadToEndAsync()
$stderrTask = $process.StandardError.ReadToEndAsync()
if (-not $process.WaitForExit(60000)) { $process.Kill(); throw 'Extracted EXE self-test timed out.' }
$stdout = $stdoutTask.GetAwaiter().GetResult()
$stderr = $stderrTask.GetAwaiter().GetResult()
[IO.File]::WriteAllText((Join-Path $buildRoot 'self-test.stdout.txt'), $stdout, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText((Join-Path $buildRoot 'self-test.stderr.txt'), $stderr, [Text.UTF8Encoding]::new($false))
if ($process.ExitCode -ne 0 -or $stdout -notmatch '(\d+) local (?:logic )?checks passed') { throw "Extracted EXE self-test failed. See $buildRoot" }
$testCount = [int]$Matches[1]
$hostTrace = Get-Content -LiteralPath $tracePath -Raw
if (-not $hostTrace.Contains((Join-Path $unpackedRoot 'coreclr.dll'))) { throw 'The host trace did not confirm the bundled runtime was loaded.' }
$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
"$zipHash  $($packageName).zip" | Set-Content -LiteralPath ($zipPath + '.sha256') -Encoding ASCII
$verification = [ordered]@{
    verifiedAtUtc=[DateTime]::UtcNow.ToString('o'); archive=(Split-Path -Leaf $zipPath); archiveBytes=(Get-Item -LiteralPath $zipPath).Length; sha256=$zipHash
    payloadFileCount=$fileManifest.Count; payloadBytes=($fileManifest | Measure-Object -Property bytes -Sum).Sum; extractedFileHashesVerified=$true
    localChecksPassed=$testCount; testExitCode=$process.ExitCode; launchedExtractedExe=$true; bundledCoreClrConfirmedByHostTrace=$true
    wirelessOperationsPerformed=$false; networkWasDisabled=$false; guiAcceptance='not_run'; cleanMachineAcceptance='not_run'
    executableSignature=(Get-AuthenticodeSignature -LiteralPath (Join-Path $unpackedRoot 'Wanwei.Windows.exe')).Status.ToString()
}
$verification | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $runRoot 'verification.json') -Encoding UTF8
Write-Output ([pscustomobject]@{ Archive=$zipPath; Sha256=$zipHash; Bytes=$verification.archiveBytes; LocalChecksPassed=$testCount; Verification=(Join-Path $runRoot 'verification.json') })
