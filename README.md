# AkariDX

某神秘肘击摇杆机音游（6 键 + 双侧拍墙 + 推摇杆吃铃铛躲弹幕，Ver.1.50 / Unity 5.6.4f1 Mono）的 Android 端移植工具链与运行时兼容层。

> **免责声明**
> 本仓库**只包含开源的移植脚本、IL 补丁器、纯 C# 音频解码器和 Android 运行时代码**，不包含任何官方游戏资源、原始 DLL、APK、OBB、曲包或服务器配置。自行构建和游玩请自备合法获取的 PC 端资源。

如果这个项目对你有帮助，或者刚好解决了你在平板/手机上推摇杆肘击的需求，**欢迎顺手点个 Star 支持一下**，也欢迎关注作者 [@Roxycrhhh（B站主页）](https://space.bilibili.com/675277794) 或提 Issue / PR。

---

## 目前支持的功能

- **纯 C# 音频解码 + 低延迟直通输出**（`HcaDecoder.cs` + `CriAudioEngine.cs`）
  - 后台线程软解 HCA v2 / ADX 音频，直接送进 Unity `OnAudioFilterRead` 256-sample DSP 混音回调，不依赖闭源原生音频库，绕开 Unity 默认 800ms 流式缓冲。
  - 支持主音量 / BGM / 音效人声独立调节，带 `-300ms ~ +300ms` 音频偏移校准。
- **触控 + 外接手台（USB 直连 / `mu3io` DLL 驱动 / 键鼠）**（`OngekiTouchUI.cs` + `UsbHidControllerBridge.java` + `ControllerDllManager.cs`）
  - 默认横屏双侧大按键布局（设置里可切回竖屏，自动适配挖孔屏），包含 `LW / L1~L3 / R1~R3 / RW`、`L-M / R-M` 和双侧摇杆条（绝对/相对拖动、灵敏度、方向反转都可调）。
  - **USB OTG 手台直连**：支持多接口复合 USB HID 手台（同时接管键盘按键 + 鼠标编码器 + HID Gamepad 按钮位图与绝对值摇杆），内置 10 键 + 摇杆实时测试条与 USB 设备查看。
  - **手台驱动 DLL (`mu3io`)**：支持直接热加载标准 `mu3io` 接口的 **C# 托管 `.dll`**（含直通安卓 USB 原始读写的 `AkariControllerApi`）与 **Android `armeabi-v7a` `.so`**；并提供 **`UdpMu3ioController.dll` + `pc_mu3io_udp_bridge.py`**，可将任意 PC 端 Windows 原生 `mu3io.dll` 手台以 500Hz 低延迟通过局域网/USB 桥接到安卓端（详见 [`PortTools/controllers_sdk/README.md`](PortTools/controllers_sdk/README.md)）。
  - 支持 USB / 蓝牙外接键盘全 16 键位自定义，外接鼠标也能直接当摇杆推。
  - 设置面板分为「网络/Aime、外接手台、触控/手感、音频/系统、扩展/Mod、关于」6 个分页，内容区可直接手指上下滑动。
- **按需实体 NFC 刷卡**（`NfcAimeBridge.java`）
  - 只有停在刷卡界面或设置页时才开启 NFC 读卡，进歌打谱和切后台自动关闭，不占帧率。
  - 支持 **MIFARE 经典卡**、**Amusement IC（本地解密 FeliCa Lite-S 印刷 20 位卡号）**、**全国交通联合公交卡（自动左补 0 到 20 位）**；刷卡页可正常查看访问码与二维码。
- **内置导入向导与性能适配**
  - 首次启动自带图形化「资源导入向导」（`SetupActivity`），支持在手机/平板里直接选 `.zip` 自动释放目录，不用手动一层层拷。
  - 支持 6 档实时分辨率（`540p ~ Native`）、3 档画质、帧率上限（60 / 90 / 120 / 不限），裁剪了巨型 Shader 死变体，并关掉了安卓无用的机台 COM 口灯光轮询线程。
  - 支持纯离线访客游玩，也支持自填联机服务器与常见 MonoMod 补丁在线开关。

---

## 设备兼容性（动手前先看）

原版 PC 端跑在 **Unity 5.6.4f1 Mono** 上，而 Unity 5.6 的安卓底包只有 32 位 `armeabi-v7a`（没有 `arm64-v8a`）：

- **能跑的设备**：Android 8 ~ 16 且芯片/系统仍支持 32 位 `armeabi-v7a` 应用的手机或平板（如骁龙 8 Gen 2 / 8+ Gen 1 / 870 / 865、主流天玑、麒麟等）。
- **原生跑不了的设备**：彻底砍掉 32 位支持且无转译层的纯 64 位机型/固件（如 Pixel 7 及之后机型、部分纯 64 位骁龙 8 Gen 3+ ROM）。
- **GPU 说明**：高通 Adreno 原生支持 DXT / BC7 纹理，默认参数即可；Mali / PowerVR 如果进游戏贴图异常，在转换资产时加 `--transcode-textures` 参数。

---

## 教程一：只有 PC 端资源，怎么在电脑上自己构建出安卓包？

仓库不放任何游戏文件，所以如果你手里只有一份 PC 端本体（目录里有 `mu3_Data`、`option` 等），按下面步骤在 Windows 上自己转换打包即可。所有脚本对你的 PC 原目录都是**只读**的，不会破坏原文件。

### 1. 准备环境（Windows）

> **省事提示**：如果直接下载了 GitHub Release 里的 **`AkariDX_PrebuiltTools.zip`**（仅包含本仓库开源源码预编译的独立单文件 `OngekiPatcher.exe` 和 `OngekiAndroidShim.dll`，不含任何官方游戏文件），解压到仓库根目录后，**不需要安装 .NET SDK**，下面直接从步骤 1 开始按提示跳过即可。所有音频、联网、二维码和系统垫片都已经纯 C# 实现，**不需要安装 Android NDK**。

- **Unity 5.6.7f1**（勾选 **Android Build Support**，提供官方 `UnityPlayer` 底包和 `gmcs`）
- **Python 3.9+**，装两个库：
  ```powershell
  pip install UnityPy lz4
  ```
- **Android SDK**（需要 `build-tools 34.0.0`、`platforms/android-34`、`platform-tools`）
- **JDK 8**（给 `javac`）和 **JDK 17+**（给 `d8` / `apksigner`）
- **.NET 8+ SDK**（仅自己编译 `PortTools/patcher` 时需要；使用 Release 预编译版可不装）
- **一份 Unity 5.6.7f1 空工程导出的基础安卓 APK**（用来拿官方 `libunity.so`、`libmono.so` 和启动壳）：
  - 用 Unity 5.6.7f1 建一个空项目 → Build Settings 切到 Android → Scripting Backend 选 **Mono**、Graphics API 选 **OpenGLES3** → Build 出一个空 APK，放到 `PortTools\build\base_unity567_android.apk`（或用环境变量 `ONGEKI_BASE_APK` 指定）。

### 2. 指定 PC 端目录

在仓库根目录打开 PowerShell，把 PC 端路径设成环境变量（把 `D:\pc_game` 换成你自己的目录）：

```powershell
$env:ONGEKI_PC_DIR = "D:\pc_game"
# 如果 Unity 或 Android SDK 不在默认位置，按需取消下面注释：
# $env:UNITY_EDITOR_DATA = "C:\Program Files\Unity\Editor\Data"
# $env:ANDROID_SDK_ROOT  = "$env:LOCALAPPDATA\Android\Sdk"
```

### 3. 依次运行构建命令

```powershell
# 1) 编译安卓外壳（导入向导 SetupActivity + NFC 桥接 + Manifest）
powershell -ExecutionPolicy Bypass -File .\PortTools\android_setup\build_android_shell.ps1

# 2) 编译 C# 运行时垫片 OngekiAndroidShim.dll（使用 Release 预编译包可跳过）
powershell -ExecutionPolicy Bypass -File .\PortTools\shim\build_shim.ps1

# 3) 对 PC 端 mu3_Data\Managed 里的托管 DLL 打安卓补丁
#    （使用 Release 预编译包直接运行：.\PortTools\build\patcher\OngekiPatcher.exe --src-managed "$env:ONGEKI_PC_DIR\mu3_Data\Managed" --out-managed .\PortTools\build\Managed）
#    （如果你想把 PC 端 BepInEx\monomod 里兼容的补丁一起合进去，先跑 apply_monomod.ps1，再把输出目录传给 --src-managed）
dotnet run --project .\PortTools\patcher -- --src-managed "$env:ONGEKI_PC_DIR\mu3_Data\Managed" --out-managed .\PortTools\build\Managed

# 4) 把 PC 端场景/内置着色器转成 GLES3，并裁剪巨型 Shader 死变体（防 32 位 OOM）
#    Mali / PowerVR 设备在第一条命令末尾加上 --transcode-textures
python .\PortTools\convert_assets.py --src "$env:ONGEKI_PC_DIR\mu3_Data" --dst .\PortTools\build\converted_data
python .\PortTools\prune_giant_shaders.py

# 5) 批量转换外部 AssetBundle 的着色器，生成覆写包
python .\PortTools\convert_shader_bundles.py "$env:ONGEKI_PC_DIR\mu3_Data\StreamingAssets\assets" .\PortTools\build\ab_override

# 6) 生成核心 OBB 并打包签名 APK（输出在 PortTools\build\out\）
powershell -ExecutionPolicy Bypass -File .\PortTools\deploy_and_run.ps1
```

全部跑完后会得到 3 样东西：
1. `PortTools\build\out\AkariDX.apk`（包名 `com.AkariDX`，已内置原创 AkariDX 全密度图标与应用名）
2. `PortTools\build\out\main.1.com.AkariDX.obb`（核心场景 OBB）
3. `PortTools\build\ab_override\`（GLES3 着色器覆写包）

然后按下面的「教程二」连同 PC 端原本的曲库素材一起放进手机/平板即可。

---

## 教程二：PC 端资源怎么导入到手机 / 平板？

**PC 端原本的曲库、谱面、音频、立绘都不需要转换**，直接放进设备就能读取。

### PC 端哪些文件要拷、哪些不用拷

| PC 端文件 / 目录 | 要不要拷 | 说明 |
|---|---|---|
| `mu3_Data/StreamingAssets/` | **必须** | 基础曲库（`A000`）、谱面、音频、立绘与 AssetBundle |
| `option/` | **推荐** | 追加曲包（`A001`、`A002` ...），想玩哪些就拷哪些 |
| `segatools.ini` / `mu3.ini` / `DEVICE/aime.txt` | 可选 | 不拷也能直接离线玩，进游戏后在设置里填就行 |
| `mu3.exe`、`amdaemon.exe`、`BepInEx/`、Windows `.dll` | **不用拷** | PC 专用程序，安卓用不到 |
| `mu3_Data/StreamingAssets/MovieData/*.usm` | 可省掉 | 视频文件体积较大，手机空间紧张可以直接不拷 |

### 导入方式 A：打成 `.zip`，用 App 自带向导导入（最省事）

1. 在电脑上按下面目录结构打成 `.zip`（选「仅存储 / 不压缩」速度最快）：
   - 核心包：`Android/obb/com.AkariDX/main.1.com.AkariDX.obb` + `AkariDX/android_ab_override/...`
   - PC 资源包：`AkariDX/mu3_Data/StreamingAssets/...` + `AkariDX/option/...`
   （全打进一个 zip 也行，分开打也行；顶层文件夹叫 `AkariDX/` 或旧版 `OngekiDX/` 导入向导都能自动识别）
2. 把 `AkariDX.apk` 和 `.zip` 传到手机或平板的 `Download` 目录。
3. 安装并打开 App，首次启动会弹出「资源导入向导」：
   - 点「授予所有文件访问权限」并打开开关；
   - 点「选择资源压缩包导入」（或「自动扫描 Download 目录」），选好 zip 等解压完；
   - 全部就绪后会自动进游戏，以后打开不再弹出向导。

### 导入方式 B：数据线 / ADB 直接拷到对应目录

如果不想打包 zip，直接把文件按下面结构放到手机内部存储根目录（`/sdcard/`）就行：

```text
/sdcard/
├── Android/
│   └── obb/
│       └── com.AkariDX/
│           └── main.1.com.AkariDX.obb       # 构建出的核心 OBB
└── AkariDX/
    ├── mu3_Data/
    │   └── StreamingAssets/                 # 直接来自 PC 端 mu3_Data/StreamingAssets
    ├── option/                              # 直接来自 PC 端 option（A001、A002...）
    ├── android_ab_override/                 # 构建出的 ab_override 改名为 android_ab_override
    ├── DEVICE/
    │   └── aime.txt                         # 20 位纯数字卡号（不放也会自动生成）
    ├── controllers/                         # 可选：手台驱动 DLL（C# mu3io .dll / ARMv7 .so）
    ├── mods/                                # 可选：自定义补丁/资源
    ├── mu3.ini                              # 可选
    └── segatools.ini                        # 可选
```

> **后面想加新曲包怎么办？**
> 直接把新的 `Axxx` 曲包放进 `/sdcard/AkariDX/option/`，或者进游戏点右上角 `SET -> 扩展/Mod` 重新打开导入向导选 zip 即可。首次启动会自动建一份 `data_cache.bin` 索引缓存，后面再进就会快很多。

---

## 进游戏后的基础配置

点右上角 **`SET`** 打开设置面板：

- **网络 / Aime**：
  - 离线玩：打开「强制离线访客模式」或点「随机生成」卡号就行。
  - 联机：填入你自己的服务器地址、Keychip ID 和 20 位卡号，点「保存并重新联网认证」（会自动写回 `segatools.ini` 和 `DEVICE/aime.txt`）。
  - NFC 刷卡：带 NFC 的手机默认开启按需刷卡，到刷卡界面贴卡即可。
- **外接手台**：支持 USB OTG 直连（点「扫描连接」并授予权限）、加载 `/sdcard/AkariDX/controllers/` 下的 `mu3io` 手台驱动 DLL（含通过 `pc_mu3io_udp_bridge.py` 转发 PC 端原生 `mu3io.dll`），并提供 10 键 + 摇杆实时测试条与全键位自定义。
- **触控 / 手感**：默认横屏双侧大按键，可在设置里调整摇杆灵敏度、反转方向、绝对/相对模式，或者切换竖屏。
- **音频 / 系统**：普通手机建议分辨率 `720p` / `900p` + 锁 `60` 帧；平板或旗舰机可以开 `1080p` / `1440p` + `120 / 不限`。用蓝牙耳机的话在音频偏移里微调一下延迟。

---

## 仓库目录说明

```text
PortTools/
├── shim/                     # C# 运行时兼容层（音频解码、触控与设置 UI、联网/刷卡、手台 DLL 管理器、ModLoader）
├── controllers_sdk/          # 手台驱动 DLL 开发模板、UdpMu3ioController 与 PC mu3io.dll 500Hz UDP 桥接脚本
├── patcher/                  # Mono.Cecil IL 补丁工具
├── native/                   # 可选/早期 ARMv7 C 参考垫片（当前全部功能已在 shim 中纯 C# 实现）
├── android_setup/            # 安卓外壳（导入向导 SetupActivity、按需 NFC、USB HID 多接口桥接、Manifest）
├── convert_assets.py         # PC 场景与内置着色器 GLCore -> GLES3 转换
├── prune_giant_shaders.py    # 裁剪巨型 Shader 死变体
├── convert_shader_bundles.py # 外部 AssetBundle 着色器批转换
├── apply_monomod.ps1         # 合并 PC 端兼容的 MonoMod 补丁
├── build_apk.py              # 组装 OBB 与 APK
└── deploy_and_run.ps1        # 对齐、签名并推送测试脚本
```

---

## 常见问题

- **HyperOS / 新版安卓用 ADB 安装报 `INSTALL_GRANT_RUNTIME_PERMISSIONS`**：用 `adb install -r` 安装，不要加 `-g`。
- **提示「与设备不兼容 / INSTALL_FAILED_NO_MATCHING_ABIS」**：设备系统已砍掉 32 位 `armeabi-v7a` 支持，Unity 5.6 无法原生运行。
- **第一次进游戏加载很慢**：首次需要扫描 `StreamingAssets` 和 `option` 生成 `data_cache.bin`，等完这一次后面就快了。
- **实体 NFC 没反应**：确认系统 NFC 已开，且当前停在刷卡界面或 `SET -> 网络/Aime` 页面（其他页面会自动关闭 NFC）。

---

## 致谢与协议

- 思路参考了 KanadeDX 等社区移植项目，离线转换依赖 [UnityPy](https://github.com/K0lb3/UnityPy) 与 [Mono.Cecil](https://github.com/jbevain/cecil)。
- 本仓库代码按 [MIT License](LICENSE) 开源。
