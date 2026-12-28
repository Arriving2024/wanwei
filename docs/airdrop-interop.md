# Android 与苹果原生分享互通

核对日期为 2026-12-27。目标是让一端保留原生操作，另一端尽量只需万维。实际协议、应用安装要求、是否接入同一网络、原网络是否保留分别验收。

## 对荣耀 Magic7 的结论

[Google 的 Android 与 iPhone 互传页](https://www.android.com/quick-share/with-iphone/)列出的荣耀设备有 Magic 8 Pro、Magic 9、Magic 9 Pro 和 Magic V6，本次未见 Magic7。[Google 帮助](https://support.google.com/android/answer/9286773?hl=en)只承诺特定设备，并提醒 Quick Share 期间可能暂时离开原 Wi-Fi。具体清单及地区版本会变，最终应在目标手机验证。不要用清单中 Pixel 的支持情况推断所有安卓手机。

[荣耀中国规格](https://www.honor.com/cn/phones/honor-magic7/spec/)显示 Magic7 搭载骁龙 8 至尊版。相同主芯片没有证明无线子系统、厂商驱动和系统权限一致。2026 年 10 月此项目对一台 Magic7 的旧探针未获得应用可用的 Wi-Fi Aware 服务。该记录无法判定后续版本的系统 Quick Share 能力，也没有测出只能使用一个 5 GHz 通道。

Google 的 [Nearby](https://github.com/google/nearby) 提供跨设备发现与传输的参考实现。此次在其默认分支中搜索 AirDrop 和 Mosey，未检出可以直接放入万维的 Google 原生兼容组件。可以用安卓的[系统分享面板](https://developer.android.com/training/sharing/send)交给已存在的分享服务。设备清单中的原生功能不应与第三方 App 的公开接口混用。

Google 提供的两种用法也需要分开看。[官方帮助的扫码章节](https://support.google.com/android/answer/9286773?hl=en)说明，在不具备 AirDrop 兼容能力的设备上，发送到苹果的扫码下载可走 Google 服务器。该选项要求联网，文件端到端加密并可下载 24 小时。万维的两张二维码用于加入临时 Wi-Fi 并打开本机网页，不上传服务器。当前访客页使用 HTTP，缺少应用层端到端加密，请只在可信设备之间传非敏感样本。

## 仓库实查

下列真机结果均为上游作者记录。本项目只参考公开接口、工程思路和兼容性证据。没有把它们的模块、驱动、二进制或协议源码复制进 0.5.0。

| 项目 | 项目实际覆盖 | 万维的选择 |
| --- | --- | --- |
| [qualcomm-airdrop](https://github.com/Th0rgal/qualcomm-airdrop/tree/a2a898905e11b5d811f03465188704fbf7c881a6) | 作者报告在 Motorola Razr 60 Ultra、SM8750 / WCN7851 上与 iPhone Air、13 mini 和 Mac 双向互传。需要 Root 和匹配的内核驱动。其 [AndroidManifest](https://github.com/Th0rgal/qualcomm-airdrop/blob/a2a898905e11b5d811f03465188704fbf7c881a6/android-app/app/src/main/AndroidManifest.xml) 将分享入口和实际传输服务分开 | 有价值的同代平台参考。项目标明自有应用 MIT、内核补丁 GPL-2.0。不可把该机专用包套用到荣耀 |
| [OPAirDrop](https://github.com/cyan-lamp/OPAirDrop/tree/756693c1d9c8aa70ed35443247ddbd72f5ae84af) | 针对 ColorOS、SM8750、指定无线芯片与驱动。APK 外还有特权依赖 | 研究发送界面和设备适配边界。未见该项目证实 MagicOS 可用 |
| [OpenAWDL](https://github.com/quanliew28/OpenAWDL/tree/adb019e11a15672de91d54db04777457b02b7ec8) | 作者记录了已改系统的 Poco F3 与 Mac 的双向结果，iPhone 尚未实测 | 可借鉴区分协议和设备验收的方式，无通用 APK |
| [AeroLink](https://github.com/Pennywise-007/AeroLink/tree/e77d92dcf8a68c5d43c44eee9e0dd597f86963d8) | 同代骁龙的未 Root 安卓接收研究。项目明列原厂系统上 AWDL 链路仍受阻 | 应用层能识别请求不代表系统能够建立底层链路 |
| [Bada](https://github.com/kyujin-cho/Bada/tree/20d962e586660d0751fb16e76f07fdc229c0bf14) | 独立实现安卓 Quick Share 通信，不依赖 Google Play 服务实现协议。作者报告与 Pixel、三星系统分享的同网及 Wi-Fi Direct 收发，明确排除苹果原生 AirDrop | 国行安卓对接其他安卓系统分享时有参考价值。GPL-3.0-or-later，保留为外部参考。Windows、iPhone 和自有机型仍须另验 |
| [AirQuickApp](https://github.com/yyyywaiwai/AirQuickApp/tree/2ad9b163b6ae02ba610aa41e7e6081e026c1a1e0) | 未越狱的苹果设备安装应用，安卓使用系统 Quick Share。主应用可尝试加入安卓临时网络。作者记录分享扩展切网受限 | 苹果安装万维时可优先研究的反方向。AGPL-3.0 项目，保留为外部参考 |
| [PixelBump](https://github.com/dailydiscussion/PixelBump/tree/19d9a3615db44bd822f197a3e1a1cfcebca77774) | 安卓运行应用，苹果使用相机和 Safari，另有 NFC 交互 | 符合苹果免安装的目标。此次万维实现的是二维码和本地访客页 |
| [NekoDrop 的 BE200 记录](https://github.com/zheznanohana/nekodrop/blob/d7f71a04d9632d9bfa12635113e0710aa7ff35d9/docs/BE200.md) | 对 Intel BE200 的按需模式和实验性并发模式有专门说明。[问题 785](https://github.com/zheznanohana/nekodrop/issues/785) 和 [问题 744](https://github.com/zheznanohana/nekodrop/issues/744) 涉及并发发现与掉速 | 适合另设实验环境验证。万维保留系统驱动，当前 Windows 建网依赖 [WiFiDirectLegacySettings](https://learn.microsoft.com/en-us/uwp/api/windows.devices.wifidirect.wifidirectlegacysettings) |

## 从国行荣耀的故障记录学到什么

[Bada 的问题 285](https://github.com/kyujin-cho/Bada/issues/285#issuecomment-5654184078)记录了一台 Android 16 荣耀 AAP-AN00 与小米手机之间的收发差异。荣耀作为接收方时，程序发出直连邀请，随后一直等待对端加入，停止处理仍在原通道到达的协商消息。[合入的修复 289](https://github.com/kyujin-cho/Bada/pull/289)让原通道持续处理协商，直连成功后才切换，并使等待操作可以取消。作者在 vivo 真机验证了修复。该记录中的荣耀型号与本项目 Magic7 不同，也无法解释 Magic7 系统弹出的断网确认。

万维的访客页直接等待设备加入独立网络，没有 Bada 的跨通道切换。此次对照检查了 `PocketServer` 的监听、处理中连接和停止逻辑，新加 `PocketServerLifecycleTest` 覆盖请求头未发完时继续服务、等候确认时停止、关闭旧端口再启动。这里只借鉴故障场景，没有在背景启用公共局域网传输。

以后接入其他平台的系统分享时，先用已支持的安卓设备作对照，分别验证「安卓万维至系统 Quick Share」和「苹果万维至系统 Quick Share」。两端若各自通过，再做双方都安装万维的交叉试验。两个项目都支持某一类 Android 设备，不能说明它们彼此已互通。

## 三条路径，分别计分

1. **原生验证**。双方开启蓝牙和 Wi-Fi。苹果选择「所有人，10 分钟」。安卓打开「Quick Share 与 AirDrop 自测」，发出随机小文本。收件人在苹果打开样本，输入其中的 6 位核对码。安卓系统 Quick Share 切到接收模式。苹果在「文件」里长按原件，选共享和隔空投送。在安卓选择收到的副本。只有双向都实际使用了相应系统入口才勾选本人确认。若未列出目标或只能扫码，请如实记录。测试结束可恢复原可见范围。
2. **免安装访客路线**。安卓或 Windows 生成临时 Wi-Fi。苹果相机依次扫描网络和网页二维码，打开后手输 8 位收发码。此路由不依赖苹果端安装软件，也不要求家庭路由器。它的成功不能作为 AirDrop 原生互通证据。
3. **苹果端安装万维**。用 Xcode 编译后先验证系统分享面板。后续在苹果主应用中评估与安卓 Quick Share 的连接，分别测试同网和安卓建临时网。当前工程没有该传输引擎。

每次记录双方型号、版本、发起入口、对方是否展示原生接收卡、是否提示断网、文件内容是否一致、原 Wi-Fi 是否出现断开事件。网络事件没有丢失只说明观察窗里没收到该事件。吞吐按最终写入的字节数与时间计算。多个频段、Wi-Fi 7、两条连接和 MLO 聚合需要独立证据。
