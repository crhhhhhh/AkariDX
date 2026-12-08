# AkariDX 外接手台 & `mu3io` 驱动 DLL 使用与开发指南

AkariDX 支持 **3 种外接手台接入方式**，所有设置均在游戏内 **「菜单 → 设置 → 外接手台」** 中管理，并内置 **10 键 + 摇杆实时测试条** 方便校验按键与摇杆方向。

---

## 方式一：USB OTG 直连手台（即插即用，免驱）

将手台通过 USB-C / OTG 线插入安卓平板或手机后，打开 **「设置 → 外接手台」** 点击 **「扫描连接」** 并授予系统 USB 权限即可使用：

- **多接口复合 USB HID 手台**：同时接管键盘（按键）、鼠标（编码器摇杆）和 Gamepad/Joystick（绝对值摇杆 + 按钮位图）多个接口。
- **已知手台自动识别**：内置 Yuancon ONGEKI Lite、常见 HID 键盘/鼠标复合手台及标准 USB HID 摇杆手台支持；点击 **「查看 USB」** 可列出所有已连接设备的 `VID:PID` 与接口类型。
- **键盘映射模式**：手台若模拟键盘按键，可在下方「键盘映射」中直接按手台实体键完成录制改键。

---

## 方式二：通过手台驱动 DLL (`mu3io`) 连接

将编译好的手台驱动放入安卓存储目录：

```text
/sdcard/AkariDX/controllers/   （或直接放到 /sdcard/AkariDX/mu3io.dll）
```

然后在游戏内 **「设置 → 外接手台 → 手台驱动 DLL (mu3io)」** 中开启开关并点击 **「扫描并加载」**。

### 支持的驱动格式

| 格式 | 说明 |
| --- | --- |
| **C# 托管 `.dll`**（推荐） | 任意基于 Mono / .NET Framework 3.5 编译的 C# `.dll`，免架构差异，直接热加载 |
| **Android 原生 `.so`** | `armeabi-v7a` (32 位 ARM) ELF 动态库，导出标准 C `mu3_io_*` 符号即可通过 `dlopen`/`dlsym` 调用 |
| **Windows 原生 `mu3io.dll`** | 安卓 ARM 无法直接执行 Windows x86/x64 原生 PE 指令，请使用下方 **方式三（UDP 桥接）** |

### 标准 `mu3io` 接口规范（C# 鸭子类型，静态或实例类均可）

```csharp
public static uint mu3_io_init();
public static uint mu3_io_poll();
public static void mu3_io_get_opbtns(out byte opbtn);             // 0x01=TEST, 0x02=SERVICE
public static void mu3_io_get_gamebtns(out byte left, out byte right);
// left : 0x01=L1, 0x02=L2, 0x04=L3, 0x08=LW(左墙), 0x10=L-MENU
// right: 0x01=R1, 0x02=R2, 0x04=R3, 0x08=RW(右墙), 0x10=R-MENU
public static void mu3_io_get_lever(out short pos);               // -32768 .. +32767
public static void mu3_io_led_set_colors(byte board, byte[] rgb); // 可选
public static void mu3_io_close();                                // 可选：卸载时释放资源
public static string GetStatus();                                 // 可选：设置页实时状态文本
```

> **需要直接读写 USB 端点（厂商私有协议 / 灯光）？**  
> 编译时引用 `OngekiAndroidShim.dll`，即可调用 `OngekiAndroidShim.AkariControllerApi` 提供的 `ListUsbDevices`、`OpenUsbDevice`、`UsbBulkRead`、`UsbBulkWrite`、`UsbControlTransfer` 与 `TriggerAimeTap`。参考模板：[UsbCustomMu3ioTemplate.cs](UsbCustomMu3ioTemplate.cs)。

---

## 方式三：将 PC 端 Windows 原生 `mu3io.dll` 桥接到安卓（500Hz 低延迟）

如果你手头只有手台厂商提供的 **Windows 原生 `mu3io.dll`**（如 Yuancon / DJDAO ONTROLLER / 自制手台驱动），可以通过随附的 UDP 桥接方案实现零改造连接：

1. 将编译好的 **`UdpMu3ioController.dll`** 放入安卓设备的 `/sdcard/AkariDX/controllers/`（可在 `AkariDX_PrebuiltTools.zip` 中获取，或运行 `build_udp_dll.ps1` 编译）。
2. 在安卓端 **「设置 → 外接手台 → 手台驱动 DLL」** 中加载 `UdpMu3ioController.dll`（默认监听 UDP 端口 `19880`，可通过 `/sdcard/AkariDX/controllers/udp_mu3io.ini` 写入 `port=19880` 自定义）。
3. 确保电脑和安卓设备在同一局域网（或手机 USB 共享网络），在 Windows 电脑上运行：

```powershell
python pc_mu3io_udp_bridge.py --dll "你的手台\mu3io.dll" --host 192.168.1.100
```

> **提示**：32 位 Windows `mu3io.dll` 请使用 32 位 Python（`py -3-32`），64 位 DLL 使用 64 位 Python（`py -3-64`）。也可加 `--demo` 参数不接手台直接测试连通性。
