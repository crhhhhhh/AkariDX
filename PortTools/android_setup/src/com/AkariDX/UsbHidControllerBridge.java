package com.AkariDX;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.hardware.usb.UsbConstants;
import android.hardware.usb.UsbDevice;
import android.hardware.usb.UsbDeviceConnection;
import android.hardware.usb.UsbEndpoint;
import android.hardware.usb.UsbInterface;
import android.hardware.usb.UsbManager;
import android.os.Build;
import android.util.Log;

import java.util.HashMap;

/**
 * Universal Android USB HID Direct Controller Bridge for AkariDX.
 *
 * Solves Linux/Android EventHub dropping mouse axes on single-interface composite
 * KB+Mouse arcade controllers (such as Yuancon ONGEKI Lite VID=0xAABB PID=0xCCD0,
 * DIY RP2040/Arduino/STM32 composite HID controllers, etc.), while leaving standard
 * keyboards/mice/gamepads untouched when not claimed.
 *
 * Parses the device's actual USB HID Report Descriptor (GET_DESCRIPTOR 0x22) to
 * automatically decode:
 * - Keyboard reports (both 6KRO boot array AND NKRO 1-bit-per-key bitmaps!)
 * - Mouse X axis (8/12/16-bit signed/unsigned, Relative dx OR Absolute X)
 * - Joystick/Gamepad X axis (Absolute X)
 */
public class UsbHidControllerBridge {
    private static final String TAG = "AkariUsbHid";
    private static final String ACTION_USB_PERM = "com.AkariDX.USB_HID_PERMISSION";
    private static final Object LOCK = new Object();

    // Active state
    private static volatile Activity sActivity = null;
    private static volatile boolean sReceiverRegistered = false;
    private static volatile boolean sRunning = false;
    private static volatile boolean sConnected = false;
    private static volatile String sDeviceName = "";
    private static volatile String sStatusText = "未连接 USB 直连手台";
    private static volatile int sPacketCount = 0;

    private static UsbDeviceConnection sConn = null;
    private static UsbInterface sIntf = null;
    private static Thread sReaderThread = null;

    // Decoded live inputs (lock-protected)
    private static float sAccumDeltaX = 0.0f;
    private static boolean sHasAbsLever = false;
    private static float sAbsLeverNorm = 0.0f; // -1.0 .. +1.0
    private static final boolean[] sUnityKeys = new boolean[512];
    private static volatile int sLastPressedUnityKey = 0;

    // Parsed HID report layout
    private static class HidLayout {
        boolean hasReportIds = false;

        // Keyboard (supports both NKRO bitmap and 6KRO array)
        int kbdReportId = -1;
        int kbdModBitOff = -1;     // 8 modifier bits (0xE0..0xE7)
        int kbdBitmapBitOff = -1;  // NKRO bitmap start bit
        int kbdBitmapUsageMin = 0;
        int kbdBitmapCount = 0;
        int kbdArrayBitOff = -1;   // 6KRO array start bit
        int kbdArrayCount = 0;
        int kbdArrayBitSize = 8;

        // Mouse X axis (UsagePage 0x01, Usage 0x30 inside Mouse collection 0x02)
        int mouseReportId = -1;
        int mouseXBitOff = -1;
        int mouseXBitSize = 8;
        boolean mouseXIsAbs = false;
        int mouseXLogMin = -127;
        int mouseXLogMax = 127;

        // Joystick/Gamepad X axis (UsagePage 0x01, Usage 0x30 inside Joystick 0x04 / Gamepad 0x05)
        int joyReportId = -1;
        int joyXBitOff = -1;
        int joyXBitSize = 16;
        int joyXLogMin = 0;
        int joyXLogMax = 65535;

        String describe() {
            StringBuilder sb = new StringBuilder();
            if (kbdReportId >= 0) {
                sb.append("KBD(id=").append(kbdReportId);
                if (kbdBitmapBitOff >= 0) sb.append(",NKRO@").append(kbdBitmapBitOff).append("x").append(kbdBitmapCount);
                if (kbdArrayBitOff >= 0) sb.append(",ARR@").append(kbdArrayBitOff).append("x").append(kbdArrayCount);
                sb.append(") ");
            }
            if (mouseReportId >= 0) {
                sb.append("MOUSE_X(id=").append(mouseReportId)
                  .append(",bit=").append(mouseXBitOff)
                  .append(",sz=").append(mouseXBitSize)
                  .append(mouseXIsAbs ? ",ABS" : ",REL")
                  .append(") ");
            }
            if (joyReportId >= 0) {
                sb.append("JOY_X(id=").append(joyReportId)
                  .append(",bit=").append(joyXBitOff)
                  .append(",sz=").append(joyXBitSize).append(")");
            }
            return sb.toString().trim();
        }
    }

    private static final BroadcastReceiver sPermReceiver = new BroadcastReceiver() {
        @Override
        public void onReceive(Context context, Intent intent) {
            if (intent == null || !ACTION_USB_PERM.equals(intent.getAction())) return;
            UsbDevice dev = intent.getParcelableExtra(UsbManager.EXTRA_DEVICE);
            boolean granted = intent.getBooleanExtra(UsbManager.EXTRA_PERMISSION_GRANTED, false);
            if (granted && dev != null) {
                openAndStartDevice(context, dev);
            } else {
                sStatusText = "用户取消了 USB 手台授权";
                Log.w(TAG, "USB permission denied for " + (dev != null ? dev.getDeviceName() : "null"));
            }
        }
    };

    private static void ensureReceiver(Activity act) {
        if (sReceiverRegistered || act == null) return;
        sReceiverRegistered = true;
        IntentFilter filter = new IntentFilter(ACTION_USB_PERM);
        try {
            if (Build.VERSION.SDK_INT >= 33) {
                act.getApplicationContext().registerReceiver(sPermReceiver, filter, Context.RECEIVER_NOT_EXPORTED);
            } else {
                act.getApplicationContext().registerReceiver(sPermReceiver, filter);
            }
        } catch (Throwable t) {
            Log.w(TAG, "registerReceiver warn: " + t.getMessage());
        }
    }

    private static boolean isKnownArcadeController(UsbDevice dev) {
        if (dev == null) return false;
        int vid = dev.getVendorId();
        int pid = dev.getProductId();
        // Yuancon ONGEKI / ONGEKI Lite (0xAABB:0xCCD0 or VID 0x1973)
        if (vid == 0xAABB && pid == 0xCCD0) return true;
        if (vid == 0x1973) return true;
        // DJDAO / Gamo2 ONTROLLER
        if (vid == 0x0E8F && pid == 0x1218) return true;
        if (vid == 0x1CCF && pid == 0x2333) return true;
        String prod = dev.getProductName();
        if (prod != null) {
            String lp = prod.toLowerCase();
            if (lp.contains("yuancon") || lp.contains("ongeki") || lp.contains("ontroller") || lp.contains("geki")) {
                return true;
            }
        }
        return false;
    }

    private static UsbInterface findHidInterface(UsbDevice dev) {
        if (dev == null) return null;
        for (int i = 0; i < dev.getInterfaceCount(); i++) {
            UsbInterface intf = dev.getInterface(i);
            if (intf.getInterfaceClass() == UsbConstants.USB_CLASS_HID) {
                for (int e = 0; e < intf.getEndpointCount(); e++) {
                    UsbEndpoint ep = intf.getEndpoint(e);
                    if (ep.getType() == UsbConstants.USB_ENDPOINT_XFER_INT &&
                        ep.getDirection() == UsbConstants.USB_DIR_IN) {
                        return intf;
                    }
                }
            }
        }
        return null;
    }

    /**
     * Auto-probe on startup: ONLY requests permission for known arcade controllers
     * (never hijacks a user's regular keyboard/mouse automatically!).
     */
    public static void autoConnectKnown(final Activity activity) {
        if (activity == null) return;
        sActivity = activity;
        ensureReceiver(activity);
        if (sConnected) return;
        scanAndConnect(activity, true);
    }

    /**
     * Manual scan triggered from Settings UI: connects to known controller first,
     * or any USB HID device with an interrupt IN endpoint.
     */
    public static void manualConnectAny(final Activity activity) {
        if (activity == null) return;
        sActivity = activity;
        ensureReceiver(activity);
        disconnect();
        scanAndConnect(activity, false);
    }

    private static void scanAndConnect(final Activity activity, boolean knownOnly) {
        try {
            UsbManager mgr = (UsbManager) activity.getSystemService(Context.USB_SERVICE);
            if (mgr == null) {
                sStatusText = "当前设备不支持 USB Host";
                return;
            }
            HashMap<String, UsbDevice> map = mgr.getDeviceList();
            if (map == null || map.isEmpty()) {
                if (!knownOnly) sStatusText = "未检测到已接入的 USB 手台";
                return;
            }
            UsbDevice chosen = null;
            for (UsbDevice d : map.values()) {
                if (findHidInterface(d) == null) continue;
                if (isKnownArcadeController(d)) {
                    chosen = d;
                    break;
                }
                if (!knownOnly && chosen == null) {
                    chosen = d;
                }
            }
            if (chosen == null) {
                if (!knownOnly) sStatusText = "未发现可用 USB HID 手台设备";
                return;
            }
            if (mgr.hasPermission(chosen)) {
                openAndStartDevice(activity, chosen);
            } else {
                sStatusText = "等待确认 USB 权限: " + safeDevLabel(chosen);
                int flags = (Build.VERSION.SDK_INT >= 31) ? PendingIntent.FLAG_MUTABLE : 0;
                Intent piIntent = new Intent(ACTION_USB_PERM);
                piIntent.setPackage(activity.getPackageName());
                PendingIntent pi = PendingIntent.getBroadcast(activity, 0, piIntent, flags);
                mgr.requestPermission(chosen, pi);
            }
        } catch (Throwable t) {
            sStatusText = "USB 扫描异常: " + t.getMessage();
            Log.w(TAG, "scanAndConnect err: " + t.getMessage());
        }
    }

    private static String safeDevLabel(UsbDevice dev) {
        String p = dev.getProductName();
        if (p != null && p.length() > 0) return p;
        return String.format("USB %04X:%04X", dev.getVendorId(), dev.getProductId());
    }

    private static void openAndStartDevice(Context ctx, final UsbDevice dev) {
        disconnect();
        try {
            UsbManager mgr = (UsbManager) ctx.getSystemService(Context.USB_SERVICE);
            final UsbInterface intf = findHidInterface(dev);
            if (mgr == null || intf == null) {
                sStatusText = "找不到 USB HID 接口";
                return;
            }
            UsbEndpoint inEp = null;
            for (int e = 0; e < intf.getEndpointCount(); e++) {
                UsbEndpoint ep = intf.getEndpoint(e);
                if (ep.getType() == UsbConstants.USB_ENDPOINT_XFER_INT &&
                    ep.getDirection() == UsbConstants.USB_DIR_IN) {
                    inEp = ep;
                    break;
                }
            }
            if (inEp == null) {
                sStatusText = "找不到 HID 中断输入端点";
                return;
            }

            final UsbDeviceConnection conn = mgr.openDevice(dev);
            if (conn == null) {
                sStatusText = "无法打开 USB 设备 (权限不足)";
                return;
            }
            if (!conn.claimInterface(intf, true)) {
                conn.close();
                sStatusText = "无法接管 USB HID 接口";
                return;
            }

            // Fetch raw HID Report Descriptor via standard USB control transfer (GET_DESCRIPTOR 0x22)
            byte[] rdesc = new byte[1024];
            int rlen = conn.controlTransfer(
                    0x81,           // Device-to-Host | Standard | Interface
                    0x06,           // GET_DESCRIPTOR
                    0x2200,         // HID Report Descriptor (0x22), index 0
                    intf.getId(),   // Interface number
                    rdesc, rdesc.length, 500);

            final HidLayout layout = (rlen > 0) ? parseHidDescriptor(rdesc, rlen) : buildFallbackLayout(dev);
            if (layout.mouseReportId < 0 && layout.kbdReportId < 0 && layout.joyReportId < 0) {
                // Fallback for known Yuancon Lite if descriptor transfer was short
                HidLayout fb = buildFallbackLayout(dev);
                layout.hasReportIds = fb.hasReportIds;
                layout.kbdReportId = fb.kbdReportId;
                layout.kbdModBitOff = fb.kbdModBitOff;
                layout.kbdBitmapBitOff = fb.kbdBitmapBitOff;
                layout.kbdBitmapUsageMin = fb.kbdBitmapUsageMin;
                layout.kbdBitmapCount = fb.kbdBitmapCount;
                layout.mouseReportId = fb.mouseReportId;
                layout.mouseXBitOff = fb.mouseXBitOff;
                layout.mouseXBitSize = fb.mouseXBitSize;
                layout.mouseXIsAbs = fb.mouseXIsAbs;
            }

            Log.i(TAG, "Connected USB HID: " + safeDevLabel(dev) +
                    " rdesc=" + rlen + "B layout=[" + layout.describe() + "]");

            sConn = conn;
            sIntf = intf;
            sDeviceName = safeDevLabel(dev);
            sConnected = true;
            sRunning = true;
            sPacketCount = 0;
            sStatusText = "已直连: " + sDeviceName + " [" + layout.describe() + "]";

            final UsbEndpoint epIn = inEp;
            final int maxPkt = Math.max(64, epIn.getMaxPacketSize());

            sReaderThread = new Thread(new Runnable() {
                @Override
                public void run() {
                    android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_URGENT_DISPLAY);
                    byte[] buf = new byte[maxPkt];
                    while (sRunning) {
                        int n = conn.bulkTransfer(epIn, buf, buf.length, 50);
                        if (n > 0) {
                            processHidPacket(buf, n, layout);
                        } else if (n < 0) {
                            // Timeout returns -1 on Android bulkTransfer; check if device detached
                            try { Thread.sleep(1); } catch (InterruptedException ie) { break; }
                        }
                    }
                }
            }, "AkariUsbHidReader");
            sReaderThread.setDaemon(true);
            sReaderThread.start();
        } catch (Throwable t) {
            sStatusText = "USB 直连失败: " + t.getMessage();
            Log.w(TAG, "openAndStartDevice err: " + t.getMessage());
            disconnect();
        }
    }

    public static void disconnect() {
        sRunning = false;
        sConnected = false;
        Thread th = sReaderThread;
        sReaderThread = null;
        if (th != null) {
            try { th.join(120); } catch (InterruptedException ignored) {}
        }
        UsbDeviceConnection conn = sConn;
        UsbInterface intf = sIntf;
        sConn = null;
        sIntf = null;
        if (conn != null) {
            try { if (intf != null) conn.releaseInterface(intf); } catch (Throwable ignored) {}
            try { conn.close(); } catch (Throwable ignored) {}
        }
        synchronized (LOCK) {
            for (int i = 0; i < sUnityKeys.length; i++) sUnityKeys[i] = false;
            sAccumDeltaX = 0.0f;
            sHasAbsLever = false;
        }
        sStatusText = "未连接 USB 直连手台";
    }

    private static HidLayout buildFallbackLayout(UsbDevice dev) {
        HidLayout l = new HidLayout();
        if (dev != null && dev.getVendorId() == 0xAABB && dev.getProductId() == 0xCCD0) {
            // Yuancon ONGEKI Input V11s fallback
            l.hasReportIds = true;
            l.kbdReportId = 1;
            l.kbdModBitOff = 8;
            l.kbdBitmapBitOff = 16;
            l.kbdBitmapUsageMin = 0;
            l.kbdBitmapCount = 102;
            l.mouseReportId = 2;
            l.mouseXBitOff = 16; // byte 0=ReportID(2), byte 1=buttons, byte 2=dx
            l.mouseXBitSize = 8;
            l.mouseXIsAbs = false;
            l.mouseXLogMin = -127;
            l.mouseXLogMax = 127;
        }
        return l;
    }

    // ---- Standard USB HID Report Descriptor Parser ----
    private static HidLayout parseHidDescriptor(byte[] desc, int len) {
        HidLayout l = new HidLayout();

        int usagePage = 0;
        int reportSize = 0;
        int reportCount = 0;
        int reportId = 0;
        int logMin = 0;
        int logMax = 0;

        int usageMin = -1;
        int usageMax = -1;
        int[] localUsages = new int[64];
        int localUsageCount = 0;

        int topAppUsagePage = 0;
        int topAppUsage = 0;
        int collDepth = 0;

        // Track cumulative input bit offset per reportId (0..255)
        int[] bitOffByReport = new int[256];

        int i = 0;
        while (i < len) {
            int prefix = desc[i++] & 0xFF;
            if (prefix == 0xFE) { // Long item
                if (i + 1 >= len) break;
                int dsz = desc[i] & 0xFF;
                i += 2 + dsz;
                continue;
            }
            int bSizeCode = prefix & 0x03;
            int bSize = (bSizeCode == 3) ? 4 : bSizeCode;
            int bType = (prefix >> 2) & 0x03;
            int bTag = (prefix >> 4) & 0x0F;
            if (i + bSize > len) break;

            int uval = 0;
            for (int b = 0; b < bSize; b++) {
                uval |= (desc[i + b] & 0xFF) << (8 * b);
            }
            int sval = uval;
            if (bSize == 1 && (uval & 0x80) != 0) sval = uval | 0xFFFFFF00;
            else if (bSize == 2 && (uval & 0x8000) != 0) sval = uval | 0xFFFF0000;
            i += bSize;

            if (bType == 1) { // Global
                switch (bTag) {
                    case 0: usagePage = uval; break;
                    case 1: logMin = sval; break;
                    case 2: logMax = sval; break;
                    case 7: reportSize = uval; break;
                    case 8:
                        reportId = uval & 0xFF;
                        l.hasReportIds = true;
                        if (bitOffByReport[reportId] == 0) bitOffByReport[reportId] = 8; // reserve ReportID byte
                        break;
                    case 9: reportCount = uval; break;
                }
            } else if (bType == 2) { // Local
                switch (bTag) {
                    case 0:
                        if (localUsageCount < localUsages.length) localUsages[localUsageCount++] = uval;
                        break;
                    case 1: usageMin = uval; break;
                    case 2: usageMax = uval; break;
                }
            } else if (bType == 0) { // Main
                if (bTag == 0x0A) { // Collection
                    if (collDepth == 0) {
                        topAppUsagePage = usagePage;
                        topAppUsage = (localUsageCount > 0) ? localUsages[0] : (usageMin >= 0 ? usageMin : 0);
                    }
                    collDepth++;
                } else if (bTag == 0x0C) { // End Collection
                    if (collDepth > 0) collDepth--;
                    if (collDepth == 0) { topAppUsagePage = 0; topAppUsage = 0; }
                } else if (bTag == 0x08) { // Input
                    int curBitOff = bitOffByReport[reportId];
                    boolean isConstant = (uval & 0x01) != 0;
                    boolean isVariable = (uval & 0x02) != 0;
                    boolean isRelative = (uval & 0x04) != 0;
                    int totalBits = reportSize * reportCount;

                    if (!isConstant) {
                        // Keyboard collection (Generic Desktop 0x01, Keyboard 0x06)
                        if (topAppUsagePage == 0x01 && topAppUsage == 0x06 && usagePage == 0x07) {
                            l.kbdReportId = reportId;
                            if (isVariable && reportSize == 1) {
                                int uMin = (usageMin >= 0) ? usageMin : (localUsageCount > 0 ? localUsages[0] : 0);
                                if (uMin == 0xE0 && reportCount == 8) {
                                    l.kbdModBitOff = curBitOff;
                                } else if (reportCount >= 32) {
                                    l.kbdBitmapBitOff = curBitOff;
                                    l.kbdBitmapUsageMin = uMin;
                                    l.kbdBitmapCount = reportCount;
                                }
                            } else if (!isVariable && reportSize == 8 && reportCount >= 1) {
                                l.kbdArrayBitOff = curBitOff;
                                l.kbdArrayCount = reportCount;
                                l.kbdArrayBitSize = reportSize;
                            }
                        }
                        // Mouse collection (Generic Desktop 0x01, Mouse 0x02) -> X axis (0x30)
                        else if (topAppUsagePage == 0x01 && topAppUsage == 0x02 && usagePage == 0x01 && isVariable) {
                            for (int f = 0; f < reportCount; f++) {
                                int u = (f < localUsageCount) ? localUsages[f] :
                                        (usageMin >= 0 ? usageMin + f : -1);
                                if (u == 0x30) { // X axis!
                                    l.mouseReportId = reportId;
                                    l.mouseXBitOff = curBitOff + f * reportSize;
                                    l.mouseXBitSize = reportSize;
                                    l.mouseXIsAbs = !isRelative;
                                    l.mouseXLogMin = logMin;
                                    l.mouseXLogMax = logMax;
                                }
                            }
                        }
                        // Joystick/Gamepad collection (0x04 / 0x05) -> X axis (0x30)
                        else if (topAppUsagePage == 0x01 && (topAppUsage == 0x04 || topAppUsage == 0x05)
                                && usagePage == 0x01 && isVariable) {
                            for (int f = 0; f < reportCount; f++) {
                                int u = (f < localUsageCount) ? localUsages[f] :
                                        (usageMin >= 0 ? usageMin + f : -1);
                                if (u == 0x30) {
                                    l.joyReportId = reportId;
                                    l.joyXBitOff = curBitOff + f * reportSize;
                                    l.joyXBitSize = reportSize;
                                    l.joyXLogMin = logMin;
                                    l.joyXLogMax = logMax;
                                }
                            }
                        }
                    }

                    bitOffByReport[reportId] = curBitOff + totalBits;
                }
                // Main items clear local state
                localUsageCount = 0;
                usageMin = -1;
                usageMax = -1;
            }
        }
        return l;
    }

    private static int readBits(byte[] data, int len, int bitOff, int bitSize, boolean signed) {
        if (bitOff < 0 || bitSize <= 0 || bitSize > 32) return 0;
        int val = 0;
        for (int b = 0; b < bitSize; b++) {
            int pos = bitOff + b;
            int byteIdx = pos >> 3;
            if (byteIdx >= len) break;
            if (((data[byteIdx] >> (pos & 7)) & 1) != 0) {
                val |= (1 << b);
            }
        }
        if (signed && bitSize < 32 && ((val & (1 << (bitSize - 1))) != 0)) {
            val |= (~0 << bitSize);
        }
        return val;
    }

    private static void processHidPacket(byte[] data, int len, HidLayout l) {
        int rid = l.hasReportIds ? (data[0] & 0xFF) : 0;

        synchronized (LOCK) {
            sPacketCount++;

            // 1. Mouse X lever packet
            if (l.mouseReportId >= 0 && rid == l.mouseReportId && l.mouseXBitOff >= 0) {
                boolean isSigned = l.mouseXLogMin < 0;
                int raw = readBits(data, len, l.mouseXBitOff, l.mouseXBitSize, isSigned);
                if (l.mouseXIsAbs) {
                    int span = Math.max(1, l.mouseXLogMax - l.mouseXLogMin);
                    float norm = ((float) (raw - l.mouseXLogMin) / (float) span) * 2.0f - 1.0f;
                    sAbsLeverNorm = Math.max(-1.0f, Math.min(1.0f, norm));
                    sHasAbsLever = true;
                } else {
                    sAccumDeltaX += (float) raw;
                    sHasAbsLever = false;
                }
            }

            // 2. Joystick X lever packet
            if (l.joyReportId >= 0 && rid == l.joyReportId && l.joyXBitOff >= 0) {
                boolean isSigned = l.joyXLogMin < 0;
                int raw = readBits(data, len, l.joyXBitOff, l.joyXBitSize, isSigned);
                int span = Math.max(1, l.joyXLogMax - l.joyXLogMin);
                float norm = ((float) (raw - l.joyXLogMin) / (float) span) * 2.0f - 1.0f;
                sAbsLeverNorm = Math.max(-1.0f, Math.min(1.0f, norm));
                sHasAbsLever = true;
            }

            // 3. Keyboard packet (NKRO bitmap or 6KRO array)
            if (l.kbdReportId >= 0 && rid == l.kbdReportId) {
                boolean[] prev = new boolean[512];
                System.arraycopy(sUnityKeys, 0, prev, 0, 512);
                for (int i = 0; i < 512; i++) sUnityKeys[i] = false;

                // Modifiers (0xE0..0xE7)
                if (l.kbdModBitOff >= 0) {
                    int mod = readBits(data, len, l.kbdModBitOff, 8, false);
                    if ((mod & 0x01) != 0) sUnityKeys[306] = true; // LeftControl
                    if ((mod & 0x02) != 0) sUnityKeys[304] = true; // LeftShift
                    if ((mod & 0x04) != 0) sUnityKeys[308] = true; // LeftAlt
                    if ((mod & 0x10) != 0) sUnityKeys[305] = true; // RightControl
                    if ((mod & 0x20) != 0) sUnityKeys[303] = true; // RightShift
                    if ((mod & 0x40) != 0) sUnityKeys[307] = true; // RightAlt
                }

                // NKRO bitmap (e.g., Yuancon ONGEKI Lite ReportID=1!)
                if (l.kbdBitmapBitOff >= 0 && l.kbdBitmapCount > 0) {
                    for (int k = 0; k < l.kbdBitmapCount; k++) {
                        int pos = l.kbdBitmapBitOff + k;
                        int bi = pos >> 3;
                        if (bi >= len) break;
                        if (((data[bi] >> (pos & 7)) & 1) != 0) {
                            int uk = hidUsageToUnityKeyCode(l.kbdBitmapUsageMin + k);
                            if (uk > 0 && uk < 512) sUnityKeys[uk] = true;
                        }
                    }
                }

                // 6KRO array
                if (l.kbdArrayBitOff >= 0 && l.kbdArrayCount > 0) {
                    for (int k = 0; k < l.kbdArrayCount; k++) {
                        int usage = readBits(data, len, l.kbdArrayBitOff + k * l.kbdArrayBitSize, l.kbdArrayBitSize, false);
                        if (usage > 0) {
                            int uk = hidUsageToUnityKeyCode(usage);
                            if (uk > 0 && uk < 512) sUnityKeys[uk] = true;
                        }
                    }
                }

                // Detect rising edge for key-rebinding UI
                for (int u = 1; u < 512; u++) {
                    if (sUnityKeys[u] && !prev[u]) {
                        sLastPressedUnityKey = u;
                        break;
                    }
                }
            }
        }
    }

    /**
     * Maps standard USB HID Keyboard/Keypad Page (0x07) usage codes to UnityEngine.KeyCode integers.
     */
    private static int hidUsageToUnityKeyCode(int usage) {
        if (usage >= 0x04 && usage <= 0x1D) return 97 + (usage - 0x04);  // A(97)..Z(122)
        if (usage >= 0x1E && usage <= 0x26) return 49 + (usage - 0x1E);  // Alpha1(49)..Alpha9(57)
        if (usage == 0x27) return 48;  // Alpha0
        if (usage == 0x28) return 13;  // Return
        if (usage == 0x29) return 27;  // Escape
        if (usage == 0x2A) return 8;   // Backspace
        if (usage == 0x2B) return 9;   // Tab
        if (usage == 0x2C) return 32;  // Space
        if (usage == 0x2D) return 45;  // Minus
        if (usage == 0x2E) return 61;  // Equals
        if (usage == 0x2F) return 91;  // LeftBracket
        if (usage == 0x30) return 93;  // RightBracket
        if (usage == 0x31) return 92;  // Backslash
        if (usage == 0x33) return 59;  // Semicolon
        if (usage == 0x34) return 39;  // Quote
        if (usage == 0x35) return 96;  // BackQuote
        if (usage == 0x36) return 44;  // Comma
        if (usage == 0x37) return 46;  // Period
        if (usage == 0x38) return 47;  // Slash
        if (usage >= 0x3A && usage <= 0x45) return 282 + (usage - 0x3A); // F1(282)..F12(293)
        if (usage == 0x4F) return 275; // RightArrow
        if (usage == 0x50) return 276; // LeftArrow
        if (usage == 0x51) return 274; // DownArrow
        if (usage == 0x52) return 273; // UpArrow
        if (usage >= 0x59 && usage <= 0x61) return 257 + (usage - 0x59); // Keypad1..9
        if (usage == 0x62) return 256; // Keypad0
        return 0;
    }

    // ---- Static polling API for C# OngekiTouchUI ----

    public static boolean isConnected() {
        return sConnected;
    }

    public static float consumeDeltaX() {
        synchronized (LOCK) {
            float d = sAccumDeltaX;
            sAccumDeltaX = 0.0f;
            return d;
        }
    }

    public static boolean hasAbsLever() {
        return sHasAbsLever;
    }

    public static float getAbsLever() {
        synchronized (LOCK) {
            return sAbsLeverNorm;
        }
    }

    public static boolean isUnityKeyHeld(int unityKeyCode) {
        if (unityKeyCode <= 0 || unityKeyCode >= 512) return false;
        return sUnityKeys[unityKeyCode];
    }

    public static int consumeLastPressedKey() {
        int k = sLastPressedUnityKey;
        sLastPressedUnityKey = 0;
        return k;
    }

    public static int getPacketCount() {
        return sPacketCount;
    }

    public static String getStatusText() {
        return sStatusText;
    }
}
