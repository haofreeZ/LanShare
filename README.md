# 局域网共享 · LanShare

Windows ⇄ Android 局域网点对点文件互传。不用连互联网，不用装运行环境，不用第三方服务——两台设备各开一个程序，配对一次，勾选文件点同步就完事。

- Windows 端：单个 `LanShare.exe`（约 85 KB），用系统自带的 .NET Framework 编译器构建，**不需要装 SDK**
- Android 端：单个 APK（约 48 KB），纯 Java，**不依赖 AndroidX 和任何第三方库**

## 特性

| | |
|---|---|
| 自动发现 | UDP 广播，局域网内互相出现，无需输入 IP |
| 手动配对 | 发起配对后**对方必须点同意**，之后才能互传 |
| 多设备 | 可同时配对多台，主页勾选哪几台就同步到哪几台 |
| 文件夹同步 | 目录递归展开，按相对路径还原目录结构 |
| 拖拽导入 | Windows：文件/文件夹直接拖进列表 |
| 粘贴导入 | Windows：在资源管理器里 `Ctrl+C`，程序里 `Ctrl+V` |
| 批量删除 | 两端都支持，勾选后可删文件或整个目录（带确认框） |
| 列表排序 | 按名称 / 大小 / 修改时间，升降序切换，目录始终在前 |
| 在线状态 | 12 秒收不到广播判定离线，主页只显示在线设备 |

## 目录

```
windows/   Windows 桌面端（C# WinForms）
android/   Android 手机端（Java）
```

## 构建

### Windows

双击 `windows\build.bat`，或：

```bat
cd windows
build.bat
```

产出 `windows\LanShare.exe`。编译器是系统自带的 `%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，Win10 1903+ / Win11 都自带，**不需要 Visual Studio，也不需要 .NET SDK**。

### Android

需要 Android SDK 和 Gradle 8.7（AGP 8.5.2 / compileSdk 34 / minSdk 26）：

```bat
cd android
gradle assembleDebug
```

产出 `android\LanShare.apk`，安装：

```bat
adb install -r android\LanShare.apk
```

## 使用

仓库里已经附带编译好的 `windows\LanShare.exe` 和 `android\LanShare.apk`，下载即可用；想自己编译见上面的「构建」。

也可以直接从 [Releases](https://github.com/haofreeZ/LanShare/releases) 下载对应平台的产物。

1. **两台设备在同一个局域网**：同一个 WiFi，或者一台 WiFi、一台网线插同一个路由器都可以——只要能互相收到 UDP 广播（同一网段）。路由器开了「AP 隔离 / 客户端隔离」的话收不到，需要在路由器里关掉。
2. **启动程序**
   - **Windows**：双击 `windows\LanShare.exe`。首次运行会弹防火墙提示，勾选「专用网络」再点「允许访问」，否则手机连不上。
   - **Android**：安装 `android\LanShare.apk` 后启动。首次启动会申请「所有文件访问权限」，允许后才能在共享文件夹里读写。

   刚启动时两边都是空的：没有配对设备、列表里也没有文件。

| Windows 刚启动 | Android 刚启动 |
|:---:|:---:|
| <img src="docs/windows-start.png" width="420"> | <img src="docs/android-start.png" width="240"> |

3. **设置共享文件夹**
   - Windows：右上角 ⚙ → 传输设置 → 浏览…（默认 `C:\Users\<你>\LanShare`）
   - Android：右上角 ⚙ → 传输设置 → 选择文件夹（默认 `内部存储/Download/LanShare`）

| Windows 传输设置 | Android 传输设置 |
|:---:|:---:|
| <img src="docs/windows-transfer.png" width="420"> | <img src="docs/android-transfer.png" width="240"> |

4. **配对**：任选一侧发起，另一侧确认。配对前两边都是「还没有配对设备」：

| Windows 未配对 | Android 未配对 |
|:---:|:---:|
| <img src="docs/windows-pair-empty.png" width="420"> | <img src="docs/android-pair-empty.png" width="240"> |

   **从 Windows 发起**：点「配对」后 Windows 状态栏显示「已向 xx 发送配对请求，等待对方确认…」，手机同时弹出确认框。

| Windows（发起方） | Android（收到请求） |
|:---:|:---:|
| <img src="docs/windows-pair-waiting.png" width="420"> | <img src="docs/android-pair-dialog.png" width="240"> |

   **从 Android 发起**：手机上显示等待对方确认，Windows 同时弹出确认框。

| Android（发起方） | Windows（收到请求） |
|:---:|:---:|
| <img src="docs/android-pair-waiting.png" width="240"> | <img src="docs/windows-pair-dialog.png" width="330"> |

   两端的确认框都是 **60 秒内未响应即自动拒绝**——避免一方超时放弃、另一方后来却配上了，变成单边配对。

   两边都点同意后，各自出现在对方的「已配对设备」里：

| Windows 已配对 | Android 已配对 |
|:---:|:---:|
| <img src="docs/windows-pair.png" width="420"> | <img src="docs/android-pair.png" width="240"> |

5. **同步**：把文件/文件夹放进共享文件夹（或直接拖拽/粘贴进程序），勾选要传的内容，勾选接收设备，点「同步到 xx」。

| Windows 主界面 | Android 主界面 |
|:---:|:---:|
| <img src="docs/windows-main.png" width="420"> | <img src="docs/android-main.png" width="240"> |

## 安全说明

- 只监听局域网，不向公网发起任何连接，不经过任何服务器。
- 配对必须**对方确认**才建立，未配对的设备推送会被 `403` 拒绝。
- 重新配对同样要确认：**已配对的设备再次请求配对时，只有请求方带对了当前 token 才允许静默更新地址**，否则一律弹确认框（并显示新旧 IP）。token 只在用户点同意时才可能被替换。
- 已配对设备的地址不会被 UDP 广播直接改写：广播是无鉴权的（id 和地址都由发送方随便填），所以只接受两种情况——广播里的地址没变（只更新端口），或者这个新地址是对端刚用**正确 token** 主动连进来时的源地址。验证过程不会把 token 发给任何人，否则等于把凭据送给冒充者。
- 每个请求都校验 `X-Peer-Id` + `X-Token`（定长比较），token 不匹配直接拒绝。
- 配对凭证**只存在内存里**，不写磁盘，进程退出即失效。
- **传输是明文 HTTP，没有加密**：同一个二层网络里如果有人抓包（公共 WiFi、共享热点的 ARP 欺骗），token 会被看到。这个工具的安全边界是「可信局域网」（家里、自己的热点）；在咖啡厅、酒店、公司这类同网段有陌生人的环境下不要使用。

配对决策的自检可以独立运行，两端用例一一对应：

```bat
windows\tests\run.bat     :: C# 侧 51 项
android\tests\run.bat     :: Java 侧 50 项
```

## 已知限制

- **接收时对方程序必须开着**：Android 端没有常驻前台服务，App 被系统杀掉后收不到推送。
- **不同步删除**：删除只删本端，对方那份还在。
- **同名覆盖**：不判断新旧，直接覆盖。
- **无断点续传**：大文件中断要重传。
- **广播被路由器拦截时**：Windows 端可用「本网段其它设备 → 尝试连接」兜底；Android 端没有 root 读不到 ARP 表，只能扫到装了本程序的设备。
- **「尝试连接」只能连 Windows 目标**：该兜底固定连 8686 端口（Windows 默认端口）；Android 端 HTTP 端口由系统随机分配，探测不到。
- **「尝试连接」是单边配对**：该入口不知道对方 id，对方会把你加进列表，但你这边不会落库，界面上却提示「配对成功」；请在对方设备上发起正常配对。

## 常见问题

**Q：对方不出现？**
先确认在同一个局域网（能互相收到广播）、对方程序在前台、Windows 防火墙已允许。Windows 端可以点设置里的「扫描设备」，还能列出同网段没装程序的设备。

**Q：显示离线？**
只是对方程序没开或不在同一网络。重新打开对方程序，几秒内会自动恢复在线；**不需要重新配对**（除非对方重启过程序）。

**Q：同步报 `Failed to connect`？**
对方已经不在线了。程序会自动跳过这台设备剩下的文件，其它设备继续同步。

## 许可

MIT License，详见 [LICENSE](LICENSE)。
