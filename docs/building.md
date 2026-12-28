# 从源码构建

## 0.5.0 预览版

### 官网与离线验证

直接打开 `site/index.html` 即可预览官网。`python scripts/Package-Site.py` 只打包九个静态文件，写入 `artifacts/wanwei-site-0.5.0-beta.1.zip`。解压到静态站点根目录或项目子目录并保留相对路径。官网静态包不含安装包、个人密钥或报告。安卓二维码、安卓按钮和 Windows 按钮均指向 GitHub 上对应的 0.5.0 Beta 1 附件。更新版本时一并替换二维码、下载地址、文案和版本断言。

`node scripts/Test-Site.cjs` 需要 Node.js、Playwright、Edge 和 Playwright WebKit。在临时回环端口与文件系统上复测导航、图片、交互、十种宽度和下载目标。测试只验证本地站点，不打开外部下载链接。若有本地套件，可将公开和离线站点目录作为两个参数传入。

### 客户端构建

保留 Android、Windows 两个目录的相对位置，Windows 项目嵌入安卓目录中的本地访客页。Windows 锁定 .NET SDK 10.0.401 和 QRCoder 1.8.0。便携包自带 .NET、Windows Desktop 与 ASP.NET Core 运行时。安卓需 JDK 17、SDK 36、Build Tools 36.0.0 和 Gradle 8.13。源码不包含任何密钥。

Windows 项目工具已就绪时，在仓库根目录按需运行以下命令。第一组不安装程序也不打开无线开关。

```powershell
.\scripts\Test-Windows.ps1
.\scripts\Package-Windows.ps1
.\scripts\Build-Android.ps1 -Preview
```

构建脚本支持热缓存下的 `-Offline`。Android 输出在 `artifacts/android/wanwei-android-0.5.0-preview.apk`，安装时用 `.\scripts\Install-Android.ps1 -Preview`。只接受一台已授权的 USB 手机。预览包用本机开发证书签名，关闭调试且无 USB 实验预授权组件。签名不同时不要为升级卸载旧应用。保留实验室入口和此前的 Debug 构建。

没有项目工具时可在 Android Studio 或标准 Android 开发环境进入 `apps/android` 执行 `.\gradlew.bat :app:assemblePreview :app:lintPreview :app:testPreviewUnitTest`。Windows 单元测试工作进程若无法读取中文路径，请使用上面的工程内脚本或一个兼容的工作目录。

- `scripts/Test-GuestInterop.cjs` 用已编译的 Kotlin 主类、测试类、Kotlin 标准库、ZXing Core、JUnit 组成 `WANWEI_JVM_CP`，并从环境读取 `WANWEI_JAVA`、`WANWEI_DOTNET` 和 `WANWEI_APP`（应用 DLL）。配置 Playwright、Edge 与 WebKit 后可运行。令 `WANWEI_LARGE_TEST=1` 额外检查 256 MiB 写入和落盘摘要。
- `node scripts/Test-WindowsGuest.cjs <Windows可执行文件>` 使用相同浏览器检查 Windows 访客服务，仅监听回环。
- `node scripts/Test-PreviewEmulator.cjs <Windows可执行文件> <预览APK>` 只针对项目模拟器 `wanwei_api36`。先构建 `:app:assemblePreviewAndroidTest`，测试组件在独立 APK 内，测试后移除。测试用 ADB 端口转发，不能用于无线性能结论。
- `node scripts/Test-LargeTransfer.cjs <Windows可执行文件>` 使用同一套 JVM 环境和浏览器检查 32 MiB 加 73 字节样本。加 `--bulk` 执行 4 GiB 加 73 字节的 Windows / Kotlin 回环，或用 `--browser-bulk` 检查两种浏览器同等大小的原生下载和上传。设置 `WANWEI_BULK_DIR` 指向支持大文件和硬链接的独立工作目录，请预留 16 GiB 以上可用空间。测试后只删除本轮样本。
- `WANWEI_APK_BULK=4G` 让前述模拟器测试执行 4 GiB 加 73 字节双向回环，需 AVD 的数据分区有至少两份大文件空间。`WANWEI_APK_BULK=1` 使用 512 MiB 加 73 字节样本。
- `node scripts/Test-CastRehearsal.cjs <Windows可执行文件>` 从离屏 WPF 控件真实进入本机试投，使用测试浏览器并核验清屏、两端停止、关端口和重试。`node scripts/Test-Cast.cjs <Windows可执行文件>` 检查动态测试图、错码、拒绝、已占用连接和浏览器帧间隔。两者只使用回环，均不采集桌面。
- `Wanwei.Windows.exe --cast-gpu-check` 建立图形设备，`--cast-visual-check` 只采集本程序自行生成的离屏色块，`--wifi-links` 只读取无线状态。图形测试需要本机图形支持。应用是 Windows 图形程序，建议将自测输出重定向到本地日志。
- 只有主动运行 `Wanwei.Windows.exe --guest-radio-check` 时才执行该项独立建网检查。它不自动打开无线开关，不创建文件服务。电脑需先开启 Wi-Fi，系统可能切换无线状态。
- `scripts/Test-AppleStructure.py` 需 tree-sitter、tree-sitter-swift、openstep-parser。Mac 上用 `bash apps/apple/check-on-mac.sh` 做真正的不签名构建。

## 旧版实验室记录与环境说明

更新：2026-10-18。Windows 与 Android 开发源码为 0.3.2，已加入自动端口提示和 Android 重连清理修复；已发布 0.3.1 的物理设备结果与新流程待验项目见[文件实验记录](p0-file-transfer.md)。源码不包含 SDK、原始设备报告、签名密钥或个人媒体。

## Windows

优先验证环境为 Windows 11 x64，固定 .NET SDK 10.0.401。根目录 `Start-Windows.cmd` 初始化项目内工具、构建并打开程序；首次需联网，不需要管理员权限。

只做本地逻辑检查（不扫描无线）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Test-Windows.ps1
```

生成自带运行时的便携 ZIP：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/Package-Windows.ps1
```

详见 [便携包说明](windows-portable-package.md)。开发构建和便携包均未做可信发布者代码签名；不要求关闭系统安全设置。

当前 0.3.2 开发构建的 315 项本地检查通过，包括平台 TLS 1.3、本机角色互换、错误公钥指纹拒绝、自动端口提示、系统关联查询及有界枚举恢复边界。后者使用可注入的假原生操作验证生产编排；额外的无无线界面检查验证真实 STA 排队跨过原截止时间时不会发起调用。这些结果不能替代 Windows ↔ 手机的物理无线测试。

## Android

安装 JDK 17、Android SDK Platform 36、Build Tools 36.0.0，配置 `JAVA_HOME` 和 `ANDROID_HOME`。可由 Android Studio SDK Manager 安装；`local.properties` 只留本机。项目使用 AGP 8.13.2、Kotlin 2.2.21、Gradle 8.13，wrapper 固定官方分发校验值。

在 `apps/android` 下运行：

```powershell
.\gradlew.bat --no-daemon :app:assembleDebug :app:lintDebug :app:testDebugUnitTest
```

macOS/Linux 使用 `./gradlew`。首次需要联网。Windows/JDK 在中文路径中可能遇到 Gradle 测试进程参数文件问题；遇到时可将干净克隆放到纯 ASCII 路径重试，不把它误判成无线失败。

输出为 `app/build/outputs/apk/debug/app-debug.apk`，使用本机 Android Debug 签名，供个人设备实验；不是应用商店正式签名。不同开发机器的 Debug 签名可能不同，不能直接覆盖另一签名的安装，不自动卸载旧应用。

0.3.2（Android build 11）的编译、Lint、62 项本地测试与 APK v2 签名校验已通过，其中17项覆盖新增独立2.4 GHz空组探针的所有权、时限和清理边界。本轮 APK 已安装到荣耀且传输身份保留；自主空组检测已实际完成，原 AP为2437 MHz、组为2412 MHz，采样无原AP变化或丢失、组清理确认。定位已恢复原状态；该结果不验证原5 GHz Wi-Fi组合或跨设备文件收发，见文件实验记录。能力探测的最低系统版本仍为 Android 8；安全文件实验要求 Android 10/API 29 以上的平台 TLS 1.3。应用传输身份的私钥由 AndroidKeyStore 保管，公开报告只包含公钥证书与指纹。

连接自己的测试设备、授权 USB 调试后，可用 SDK 的 `adb install -r` 安装。开启 WLAN，按系统提示授予附近设备等权限。授权由设备持有人处理。

`scripts/Build-Android.ps1`、`Install-Android.ps1` 和 USB 诊断脚本使用维护者的 `.tools` 布局。普通贡献者优先使用上述标准 SDK + wrapper；本地脚本不会为干净克隆安装整个 Android 工具链。MTP 取报告脚本仅适配既有实验设备名。

普通文件实验需双方线下核对完整公钥，并逐次接受文件请求。0.3.2 默认由 Windows 建组、手机作为客户端时自动交换接收端口；手工模式需要明确切换并交换本次端口。默认建连观察窗口为 20 秒；勾选文件实验后为 180 秒。Debug 版可以额外显式启用受限的 USB 辅助固定数据实验，连接窗口最多 600 秒，每个已认证文件会话仍最多 180 秒；离开页面会关闭辅助实验和文件任务。详见 [文件实验步骤](p0-file-transfer.md)。USB 不承载文件内容，辅助固定实验也不能证明自动端口交换或普通用户的一键收发已经验收。

## Apple

Windows 可编辑 Swift/SwiftUI 和项目配置。Apple 应用的编译、签名和完整真机调试需要兼容的 Mac 与 Xcode。iPad 开发者模式不提供 Windows 缺少的 Apple SDK。

将整个 `apps/apple` 复制或克隆到 Mac，运行 `bash check-on-mac.sh` 做不签名构建，再按 [真机步骤](apple-p0-quickstart.md) 配置 Team、Wi-Fi Aware 能力并连接 iPad。编译成功仍不代表签名成功或无线互通。

GitHub macOS runner 可以远程检查源码编译，但无法接触桌边的 iPad，也不代替本地无线实测。本仓库不向 CI 上传 Apple 证书或描述文件。

## 自动检查

GitHub Actions 在 Windows 与 Linux 分别构建并运行现有逻辑测试，Apple job 在 macOS 尝试不签名编译。检查不扫描附近设备、不配对、不自动发布；结果只代表对应提交的构建和逻辑验证。
