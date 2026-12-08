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

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;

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
    private static volatile int sConnectedVid = 0;
    private static volatile int sConnectedPid = 0;

    private static UsbDevice sCurrentDev = null;
    private static UsbDeviceConnection sConn = null;
    private static final List<UsbInterface> sClaimedIntfs = new ArrayList<UsbInterface>();
    private static final List<Thread> sReaderThreads = new ArrayList<Thread>();
    private static final List<Process> sRootProcs = new ArrayList<Process>();
    private static volatile boolean sRootConnected = false;

    // Raw USB pass-through handle for C# Controller DLL drivers (supports Vendor-Specific / CDC / custom HID!)
    private static final Object RAW_LOCK = new Object();
    private static UsbDeviceConnection sRawConn = null;
    private static UsbInterface sRawIntf = null;
    private static UsbEndpoint sRawInEp = null;
    private static UsbEndpoint sRawOutEp = null;
    private static volatile boolean sRawConnected = false;
    private static volatile int sRawVid = 0;
    private static volatile int sRawPid = 0;
    private static volatile int sPendingRawVid = 0;
    private static volatile int sPendingRawPid = 0;
    private static volatile int sPendingRawIntf = -1;

    // Decoded live inputs (lock-protected)
    private static float sAccumDeltaX = 0.0f;
    private static boolean sHasAbsLever = false;
    private static float sAbsLeverNorm = 0.0f; // -1.0 .. +1.0
    private static final boolean[] sUnityKeys = new boolean[512];
    private static volatile int sLastPressedUnityKey = 0;
    private static volatile int sGamepadButtonMask = 0; // HID UsagePage 0x09 buttons 1..32 -> bits 0..31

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

        // Gamepad/Arcade buttons (UsagePage 0x09)
        int btnReportId = -1;
        int btnBitOff = -1;
        int btnCount = 0;
        int btnUsageMin = 1;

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
                  .append(",sz=").append(joyXBitSize).append(") ");
            }
            if (btnReportId >= 0 && btnCount > 0) {
                sb.append("BTN(id=").append(btnReportId)
                  .append(",x").append(btnCount).append(")");
            }
            return sb.toString().trim();
        }
    }

    private static final BroadcastReceiver sPermReceiver = new BroadcastReceiver() {
        @Override
        public void onReceive(Context context, Intent intent) {
            if (intent == null) return;
            String act = intent.getAction();
            if (UsbManager.ACTION_USB_DEVICE_ATTACHED.equals(act)) {
                UsbDevice att = intent.getParcelableExtra(UsbManager.EXTRA_DEVICE);
                Log.i(TAG, "USB device attached broadcast: " + (att != null ? safeDevLabel(att) : "null"));
                if (att != null && isKnownArcadeController(att) && !sConnected) {
                    UsbManager mgr = (UsbManager) context.getSystemService(Context.USB_SERVICE);
                    if (mgr != null && mgr.hasPermission(att)) {
                        openAndStartDevice(context, att);
                    } else if (sActivity != null) {
                        scanAndConnect(sActivity, true);
                    }
                }
                return;
            }
            if (UsbManager.ACTION_USB_DEVICE_DETACHED.equals(act)) {
                UsbDevice det = intent.getParcelableExtra(UsbManager.EXTRA_DEVICE);
                if (det != null && sCurrentDev != null && det.getDeviceId() == sCurrentDev.getDeviceId()) {
                    disconnect();
                    sStatusText = "USB 手台已拔出";
                }
                if (det != null && sRawConnected && det.getVendorId() == sRawVid && det.getProductId() == sRawPid) {
                    closeRawDevice();
                }
                return;
            }
            if (!ACTION_USB_PERM.equals(act)) return;
            UsbDevice dev = intent.getParcelableExtra(UsbManager.EXTRA_DEVICE);
            boolean granted = intent.getBooleanExtra(UsbManager.EXTRA_PERMISSION_GRANTED, false);
            if (granted && dev != null) {
                if (sPendingRawIntf >= 0 && dev.getVendorId() == sPendingRawVid && dev.getProductId() == sPendingRawPid) {
                    int idx = sPendingRawIntf;
                    sPendingRawIntf = -1;
                    openRawDeviceInternal(context, dev, idx);
                } else {
                    openAndStartDevice(context, dev);
                }
            } else {
                sPendingRawIntf = -1;
                sStatusText = "用户取消了 USB 手台授权";
                Log.w(TAG, "USB permission denied for " + (dev != null ? dev.getDeviceName() : "null"));
            }
        }
    };

    private static void ensureReceiver(Activity act) {
        if (sReceiverRegistered || act == null) return;
        sReceiverRegistered = true;
        IntentFilter filter = new IntentFilter(ACTION_USB_PERM);
        filter.addAction(UsbManager.ACTION_USB_DEVICE_ATTACHED);
        filter.addAction(UsbManager.ACTION_USB_DEVICE_DETACHED);
        try {
            if (Build.VERSION.SDK_INT >= 33) {
                // MUST be RECEIVER_EXPORTED on Android 13+/14+ (HyperOS) so system_server USB permission broadcasts arrive!
                act.getApplicationContext().registerReceiver(sPermReceiver, filter, Context.RECEIVER_EXPORTED);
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
        // SEGA IO4 / mu3io-simgeki
        if (vid == 0x0CA3 && pid == 0x0021) return true;
        String prod = dev.getProductName();
        if (prod != null) {
            String lp = prod.toLowerCase();
            if (lp.contains("yuancon") || lp.contains("ongeki") || lp.contains("ontroller") || lp.contains("geki")) {
                return true;
            }
        }
        return false;
    }

    private static List<UsbInterface> findAllHidInterfaces(UsbDevice dev) {
        List<UsbInterface> list = new ArrayList<UsbInterface>();
        if (dev == null) return list;
        for (int i = 0; i < dev.getInterfaceCount(); i++) {
            UsbInterface intf = dev.getInterface(i);
            if (intf.getInterfaceClass() == UsbConstants.USB_CLASS_HID) {
                for (int e = 0; e < intf.getEndpointCount(); e++) {
                    UsbEndpoint ep = intf.getEndpoint(e);
                    if ((ep.getType() == UsbConstants.USB_ENDPOINT_XFER_INT ||
                         ep.getType() == UsbConstants.USB_ENDPOINT_XFER_BULK) &&
                        ep.getDirection() == UsbConstants.USB_DIR_IN) {
                        list.add(intf);
                        break;
                    }
                }
            }
            if (list.size() >= 4) break;
        }
        return list;
    }

    private static UsbInterface findHidInterface(UsbDevice dev) {
        List<UsbInterface> list = findAllHidInterfaces(dev);
        return list.isEmpty() ? null : list.get(0);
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

    private static int sPermReqCounter = 100;

    private static void requestUsbPermOnUiThread(final Activity activity, final UsbManager mgr, final UsbDevice dev) {
        sStatusText = "等待确认 USB 权限: " + safeDevLabel(dev);
        Log.i(TAG, String.format("Requesting USB permission for %04X:%04X (%s)",
                dev.getVendorId(), dev.getProductId(), safeDevLabel(dev)));
        Runnable r = new Runnable() {
            @Override
            public void run() {
                try {
                    int flags = PendingIntent.FLAG_UPDATE_CURRENT;
                    if (Build.VERSION.SDK_INT >= 31) flags |= PendingIntent.FLAG_MUTABLE;
                    Intent piIntent = new Intent(ACTION_USB_PERM);
                    piIntent.setPackage(activity.getPackageName());
                    int reqCode = ++sPermReqCounter;
                    PendingIntent pi = PendingIntent.getBroadcast(
                            activity.getApplicationContext(), reqCode, piIntent, flags);
                    mgr.requestPermission(dev, pi);
                } catch (Throwable t) {
                    sStatusText = "请求 USB 权限异常: " + t.getMessage();
                    Log.w(TAG, "requestPermission err: " + t.getMessage());
                }
            }
        };
        try {
            activity.runOnUiThread(r);
        } catch (Throwable t) {
            r.run();
        }
    }

    private static void scanAndConnect(final Activity activity, boolean knownOnly) {
        try {
            UsbManager mgr = (UsbManager) activity.getSystemService(Context.USB_SERVICE);
            if (mgr == null) {
                sStatusText = "当前设备不支持 USB Host";
                return;
            }
            HashMap<String, UsbDevice> map = mgr.getDeviceList();
            List<UsbDevice> allDevs = new ArrayList<UsbDevice>();
            if (map != null) allDevs.addAll(map.values());

            // Fallback: check Activity launch/attach intent EXTRA_DEVICE
            try {
                Intent actIntent = activity.getIntent();
                if (actIntent != null) {
                    UsbDevice extraDev = actIntent.getParcelableExtra(UsbManager.EXTRA_DEVICE);
                    if (extraDev != null) {
                        boolean dup = false;
                        for (int i = 0; i < allDevs.size(); i++) {
                            if (allDevs.get(i).getDeviceId() == extraDev.getDeviceId()) { dup = true; break; }
                        }
                        if (!dup) allDevs.add(extraDev);
                    }
                }
            } catch (Throwable ignored) {}

            Log.i(TAG, "scanAndConnect(knownOnly=" + knownOnly + "): found " + allDevs.size() + " USB device(s)");
            if (allDevs.isEmpty()) {
                if (!knownOnly) sStatusText = "未检测到 USB 设备 (请检查 OTG 线/供电，或重插手台)";
                return;
            }

            UsbDevice chosen = null;
            UsbDevice fallbackNonHub = null;
            for (int i = 0; i < allDevs.size(); i++) {
                UsbDevice d = allDevs.get(i);
                boolean hasHid = (findHidInterface(d) != null);
                boolean known = isKnownArcadeController(d);
                Log.i(TAG, String.format("  USB[%d]: %04X:%04X name=%s cls=%d intfs=%d hid=%b known=%b perm=%b",
                        i, d.getVendorId(), d.getProductId(), safeDevLabel(d),
                        d.getDeviceClass(), d.getInterfaceCount(), hasHid, known, mgr.hasPermission(d)));
                if (known && hasHid) {
                    chosen = d;
                    break;
                }
                if (known && chosen == null) {
                    chosen = d;
                }
                if (!knownOnly && hasHid && chosen == null) {
                    chosen = d;
                }
                if (!knownOnly && d.getDeviceClass() != UsbConstants.USB_CLASS_HUB && fallbackNonHub == null) {
                    fallbackNonHub = d;
                }
            }
            if (chosen == null && !knownOnly) {
                chosen = fallbackNonHub;
            }
            if (chosen == null) {
                if (!knownOnly) sStatusText = "仅检测到 USB Hub，未发现手台设备 (请检查手台供电/模式)";
                return;
            }
            if (mgr.hasPermission(chosen)) {
                openAndStartDevice(activity, chosen);
            } else {
                requestUsbPermOnUiThread(activity, mgr, chosen);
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
            List<UsbInterface> hidIntfs = findAllHidInterfaces(dev);
            if (mgr == null || hidIntfs.isEmpty()) {
                sStatusText = "找不到 USB HID 接口";
                return;
            }

            final UsbDeviceConnection conn = mgr.openDevice(dev);
            if (conn == null) {
                sStatusText = "无法打开 USB 设备 (权限不足)";
                return;
            }

            sConn = conn;
            sCurrentDev = dev;
            sConnectedVid = dev.getVendorId();
            sConnectedPid = dev.getProductId();
            sDeviceName = safeDevLabel(dev);
            sPacketCount = 0;
            sRunning = true;

            StringBuilder layoutSummary = new StringBuilder();
            int startedCount = 0;

            for (int idx = 0; idx < hidIntfs.size(); idx++) {
                final UsbInterface intf = hidIntfs.get(idx);
                UsbEndpoint inEp = null;
                for (int e = 0; e < intf.getEndpointCount(); e++) {
                    UsbEndpoint ep = intf.getEndpoint(e);
                    if (ep.getType() == UsbConstants.USB_ENDPOINT_XFER_INT &&
                        ep.getDirection() == UsbConstants.USB_DIR_IN) {
                        inEp = ep;
                        break;
                    }
                }
                if (inEp == null) continue;
                if (!conn.claimInterface(intf, true)) {
                    Log.w(TAG, "Could not claim HID interface #" + intf.getId());
                    continue;
                }
                sClaimedIntfs.add(intf);

                byte[] rdesc = new byte[1024];
                int rlen = conn.controlTransfer(
                        0x81, 0x06, 0x2200, intf.getId(), rdesc, rdesc.length, 500);

                final HidLayout layout = (rlen > 0) ? parseHidDescriptor(rdesc, rlen) : buildFallbackLayout(dev);
                if (idx == 0 && layout.mouseReportId < 0 && layout.kbdReportId < 0 && layout.joyReportId < 0 && layout.btnReportId < 0) {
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

                String desc = layout.describe();
                if (desc.length() > 0) {
                    if (layoutSummary.length() > 0) layoutSummary.append(" + ");
                    layoutSummary.append(desc);
                }

                final UsbEndpoint epIn = inEp;
                final int maxPkt = Math.max(64, epIn.getMaxPacketSize());
                Thread th = new Thread(new Runnable() {
                    @Override
                    public void run() {
                        android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_URGENT_DISPLAY);
                        byte[] buf = new byte[maxPkt];
                        while (sRunning) {
                            int n = conn.bulkTransfer(epIn, buf, buf.length, 50);
                            if (n > 0) {
                                processHidPacket(buf, n, layout);
                            } else if (n < 0) {
                                try { Thread.sleep(1); } catch (InterruptedException ie) { break; }
                            }
                        }
                    }
                }, "AkariUsbHidReader-" + intf.getId());
                th.setDaemon(true);
                th.start();
                sReaderThreads.add(th);
                startedCount++;
            }

            if (startedCount == 0) {
                disconnect();
                sStatusText = "无法接管 USB HID 接口";
                return;
            }

            sConnected = true;
            String sum = layoutSummary.length() > 0 ? layoutSummary.toString() : (startedCount + " 接口");
            sStatusText = "已直连: " + sDeviceName + " [" + sum + "]";
            Log.i(TAG, "Connected USB HID (" + startedCount + " intf): " + sDeviceName + " [" + sum + "]");
        } catch (Throwable t) {
            sStatusText = "USB 直连失败: " + t.getMessage();
            Log.w(TAG, "openAndStartDevice err: " + t.getMessage());
            disconnect();
        }
    }

    public static void disconnect() {
        sRunning = false;
        sConnected = false;
        sRootConnected = false;
        sCurrentDev = null;
        sConnectedVid = 0;
        sConnectedPid = 0;

        List<Process> procs = new ArrayList<Process>(sRootProcs);
        sRootProcs.clear();
        for (int i = 0; i < procs.size(); i++) {
            try {
                Process p = procs.get(i);
                if (p != null) {
                    p.destroy();
                    if (Build.VERSION.SDK_INT >= 26) p.destroyForcibly();
                }
            } catch (Throwable ignored) {}
        }

        List<Thread> threads = new ArrayList<Thread>(sReaderThreads);
        sReaderThreads.clear();
        for (int i = 0; i < threads.size(); i++) {
            try { threads.get(i).join(120); } catch (InterruptedException ignored) {}
        }
        UsbDeviceConnection conn = sConn;
        sConn = null;
        List<UsbInterface> intfs = new ArrayList<UsbInterface>(sClaimedIntfs);
        sClaimedIntfs.clear();
        if (conn != null) {
            for (int i = 0; i < intfs.size(); i++) {
                try { conn.releaseInterface(intfs.get(i)); } catch (Throwable ignored) {}
            }
            try { conn.close(); } catch (Throwable ignored) {}
        }
        synchronized (LOCK) {
            for (int i = 0; i < sUnityKeys.length; i++) sUnityKeys[i] = false;
            sAccumDeltaX = 0.0f;
            sHasAbsLever = false;
            sGamepadButtonMask = 0;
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
                        // Gamepad / Arcade Button Page (0x09) inside Joystick / Gamepad / Vendor
                        else if (usagePage == 0x09 && isVariable && reportSize == 1 && reportCount > 0
                                && !(topAppUsagePage == 0x01 && topAppUsage == 0x02)) {
                            l.btnReportId = reportId;
                            l.btnBitOff = curBitOff;
                            l.btnCount = Math.min(32, reportCount);
                            l.btnUsageMin = (usageMin >= 0) ? usageMin : 1;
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

            // 2b. Gamepad / Arcade button bitmask (UsagePage 0x09)
            if (l.btnReportId >= 0 && rid == l.btnReportId && l.btnBitOff >= 0 && l.btnCount > 0) {
                sGamepadButtonMask = readBits(data, len, l.btnBitOff, l.btnCount, false);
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

    public static int getGamepadButtonMask() {
        return sGamepadButtonMask;
    }

    public static int getConnectedVid() {
        return sConnectedVid;
    }

    public static int getConnectedPid() {
        return sConnectedPid;
    }

    public static boolean isRootConnected() {
        return sRootConnected;
    }

    // ---- Optional Root Mode (/dev/input/event* direct reader for Boot-HID KB+Mouse controllers like Yuancon Lite) ----
    // Only invoked when the user explicitly enables Root Mode in Settings on a rooted device.
    // Non-rooted devices receive a clear message guiding them to Controller DLL mode.

    private static final String ROOT_PROBE_CMD =
            "echo UID=$(id -u); echo ARCH=$(uname -m); " +
            "for d in /sys/class/input/event*; do " +
            "[ -d \"$d/device/id\" ] || continue; " +
            "ev=${d##*/}; " +
            "bus=$(cat \"$d/device/id/bustype\" 2>/dev/null); " +
            "vid=$(cat \"$d/device/id/vendor\" 2>/dev/null); " +
            "pid=$(cat \"$d/device/id/product\" 2>/dev/null); " +
            "rel=$(cat \"$d/device/capabilities/rel\" 2>/dev/null); " +
            "abs=$(cat \"$d/device/capabilities/abs\" 2>/dev/null); " +
            "name=$(cat \"$d/device/name\" 2>/dev/null | tr '|\\r\\n' '   '); " +
            "echo \"EV|/dev/input/$ev|$bus|$vid|$pid|$rel|$abs|$name\"; " +
            "done";

    private static class RootEvNode {
        String path;
        int bus;
        int vid;
        int pid;
        boolean hasRel;
        boolean hasAbs;
        String name;
        int absCode = -1;
        int absMin = 0;
        int absMax = 0;
    }

    private static void probeRootAbsRange(RootEvNode node) {
        if (node == null || !node.hasAbs || !node.path.matches("/dev/input/event[0-9]+")) return;
        Process proc = null;
        try {
            proc = spawnSuProcess("getevent -p " + node.path);
            java.io.BufferedReader br = new java.io.BufferedReader(
                    new java.io.InputStreamReader(proc.getInputStream()));
            String line;
            boolean inAbs = false;
            while ((line = br.readLine()) != null) {
                String t = line.trim();
                if (t.startsWith("ABS ")) {
                    inAbs = true;
                    // First ABS entry may appear on the same line: "ABS (0003): 0000 : value ..., min 0, max 32767, ..."
                    int colonIdx = t.indexOf(':');
                    if (colonIdx > 0 && parseAbsLine(t.substring(colonIdx + 1).trim(), node)) break;
                    continue;
                }
                if (inAbs) {
                    if (t.length() == 0 || (!t.startsWith("0") && t.indexOf("min ") < 0)) {
                        if (t.startsWith("KEY ") || t.startsWith("REL ") || t.startsWith("MSC ") || t.startsWith("LED "))
                            inAbs = false;
                        continue;
                    }
                    if (parseAbsLine(t, node)) break;
                }
            }
            proc.waitFor();
            Log.i(TAG, String.format("Root ABS range for %s: code=%d min=%d max=%d",
                    node.path, node.absCode, node.absMin, node.absMax));
        } catch (Throwable t) {
            Log.w(TAG, "probeRootAbsRange err: " + t.getMessage());
        } finally {
            if (proc != null) {
                try { proc.destroy(); } catch (Throwable ignored) {}
            }
        }
    }

    private static boolean parseAbsLine(String s, RootEvNode node) {
        // Format: "0000  : value 16384, min 0, max 32767, fuzz 0, flat 0, resolution 0"
        int cIdx = s.indexOf(':');
        if (cIdx <= 0) return false;
        int minIdx = s.indexOf("min ");
        int maxIdx = s.indexOf("max ");
        if (minIdx < 0 || maxIdx < 0) return false;
        int code = parseHexSafe(s.substring(0, cIdx).trim());
        int minV = parseLeadingInt(s.substring(minIdx + 4));
        int maxV = parseLeadingInt(s.substring(maxIdx + 4));
        if (maxV > minV) {
            node.absCode = code;
            node.absMin = minV;
            node.absMax = maxV;
            return true;
        }
        return false;
    }

    private static int parseLeadingInt(String s) {
        if (s == null) return 0;
        s = s.trim();
        int i = 0;
        if (i < s.length() && (s.charAt(i) == '-' || s.charAt(i) == '+')) i++;
        while (i < s.length() && s.charAt(i) >= '0' && s.charAt(i) <= '9') i++;
        if (i == 0) return 0;
        try { return Integer.parseInt(s.substring(0, i)); } catch (Throwable t) { return 0; }
    }

    private static int parseHexSafe(String s) {
        if (s == null) return 0;
        s = s.trim();
        if (s.length() == 0) return 0;
        try { return Integer.parseInt(s, 16); } catch (Throwable t) { return 0; }
    }

    private static boolean isNonZeroHexMask(String s) {
        if (s == null) return false;
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if ((c >= '1' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')) return true;
        }
        return false;
    }

    private static boolean isKnownVidPidOrName(int vid, int pid, String name) {
        if (vid == 0xAABB && pid == 0xCCD0) return true;
        if (vid == 0x1973) return true;
        if (vid == 0x0E8F && pid == 0x1218) return true;
        if (vid == 0x1CCF && pid == 0x2333) return true;
        if (vid == 0x0CA3 && pid == 0x0021) return true;
        if (name != null) {
            String lp = name.toLowerCase();
            if (lp.contains("yuancon") || lp.contains("ongeki") || lp.contains("ontroller") || lp.contains("geki"))
                return true;
        }
        return false;
    }

    private static String shSingleQuote(String s) {
        if (s == null) return "''";
        return "'" + s.replace("'", "'\"'\"'") + "'";
    }

    /**
     * Launch a Root shell command safely from a 32-bit (armeabi-v7a) Android app.
     *
     * CRITICAL for KernelSU / SukiSU Ultra on ARM64 kernels:
     * A 32-bit app calling execve("/system/bin/su") enters compat_sys_execve, which can bypass
     * 64-bit KernelSU kprobe/syscall hooks and return EACCES (error=13).
     * Trampolining through 64-bit /system/bin/sh transitions to native AArch64 first so
     * exec /system/bin/su enters 64-bit sys_execve and hits KernelSU/Magisk cleanly!
     */
    private static Process spawnSuProcess(String shellCmd) throws java.io.IOException {
        String quoted = shSingleQuote(shellCmd);
        String[][] attempts = new String[][] {
            new String[] { "/system/bin/sh", "-c", "exec /system/bin/su -c " + quoted },
            new String[] { "/system/bin/sh", "-c", "exec su -c " + quoted },
            new String[] { "/system/bin/su", "-c", shellCmd },
            new String[] { "su", "-c", shellCmd }
        };
        java.io.IOException lastErr = null;
        for (int i = 0; i < attempts.length; i++) {
            try {
                return Runtime.getRuntime().exec(attempts[i]);
            } catch (java.io.IOException ioe) {
                lastErr = ioe;
            }
        }
        if (lastErr != null) throw lastErr;
        throw new java.io.IOException("No su binary executable");
    }

    private static List<String> runSuProbeLines() {
        List<String> lines = new ArrayList<String>();
        String quoted = shSingleQuote(ROOT_PROBE_CMD);
        String[][] attempts = new String[][] {
            new String[] { "/system/bin/sh", "-c", "exec /system/bin/su -c " + quoted },
            new String[] { "/system/bin/sh", "-c", "exec su -c " + quoted },
            new String[] { "/system/bin/su", "-c", ROOT_PROBE_CMD },
            new String[] { "su", "-c", ROOT_PROBE_CMD }
        };

        for (int a = 0; a < attempts.length; a++) {
            Process proc = null;
            List<String> cur = new ArrayList<String>();
            boolean gotUid0 = false;
            try {
                proc = Runtime.getRuntime().exec(attempts[a]);
                java.io.BufferedReader br = new java.io.BufferedReader(
                        new java.io.InputStreamReader(proc.getInputStream()));
                String line;
                while ((line = br.readLine()) != null) {
                    cur.add(line);
                    if (line.equals("UID=0")) gotUid0 = true;
                }
                proc.waitFor();
                if (gotUid0) {
                    Log.i(TAG, "Root su probe OK via attempt #" + a + " (" + cur.size() + " lines)");
                    return cur;
                }
                // Capture stderr for diagnostics
                java.io.BufferedReader er = new java.io.BufferedReader(
                        new java.io.InputStreamReader(proc.getErrorStream()));
                String errLine = er.readLine();
                Log.w(TAG, "Root probe attempt #" + a + " exit=" + proc.exitValue() + " err=" + errLine);
            } catch (Throwable t) {
                Log.w(TAG, "Root probe attempt #" + a + " exc: " + t.getMessage());
            } finally {
                if (proc != null) {
                    try { proc.destroy(); } catch (Throwable ignored) {}
                }
            }
        }
        return lines;
    }

    public static String getRootEvdevSummary() {
        List<String> lines = runSuProbeLines();
        boolean isRoot = false;
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < lines.size(); i++) {
            String ln = lines.get(i);
            if (ln.equals("UID=0")) isRoot = true;
            else if (ln.startsWith("EV|")) {
                String[] p = ln.split("\\|", -1);
                if (p.length >= 8) {
                    int bus = parseHexSafe(p[2]);
                    int vid = parseHexSafe(p[3]);
                    int pid = parseHexSafe(p[4]);
                    if (bus == 3 || isKnownVidPidOrName(vid, pid, p[7])) {
                        if (sb.length() > 0) sb.append(" | ");
                        sb.append(String.format("%s %04X:%04X%s%s",
                                p[1].replace("/dev/input/", ""),
                                vid, pid,
                                isNonZeroHexMask(p[5]) ? "[REL]" : "",
                                isNonZeroHexMask(p[6]) ? "[ABS]" : ""));
                    }
                }
            }
        }
        if (!isRoot) return "无 Root 权限";
        return sb.length() > 0 ? sb.toString() : "Root 正常，未发现 USB 输入节点";
    }

    public static void connectRootEvdev(final Activity activity) {
        if (activity != null) sActivity = activity;
        disconnect();
        sStatusText = "正在请求 Root 权限并扫描键鼠手台...";
        Thread worker = new Thread(new Runnable() {
            @Override
            public void run() {
                connectRootEvdevSync();
            }
        }, "AkariRootProbe");
        worker.setDaemon(true);
        worker.start();
    }

    private static void connectRootEvdevSync() {
        List<String> lines = runSuProbeLines();
        boolean isRoot = false;
        // /system/bin/cat is a native 64-bit ELF on all 64-bit Android kernels, so kernel evdev_read()
        // always writes 24-byte struct input_event (even though uname -m inside a 32-bit app child
        // reports armv8l due to PER_LINUX32!). Check SUPPORTED_64_BIT_ABIS directly!
        boolean is64Kernel = (Build.SUPPORTED_64_BIT_ABIS != null && Build.SUPPORTED_64_BIT_ABIS.length > 0);
        int evSize = is64Kernel ? 24 : 16;
        List<RootEvNode> knownNodes = new ArrayList<RootEvNode>();
        List<RootEvNode> usbNodes = new ArrayList<RootEvNode>();

        for (int i = 0; i < lines.size(); i++) {
            String ln = lines.get(i);
            if (ln.equals("UID=0")) {
                isRoot = true;
            } else if (ln.startsWith("ARCH=")) {
                String arch = ln.substring(5).trim().toLowerCase();
                if (arch.contains("64") || arch.contains("v8")) evSize = 24;
            } else if (ln.startsWith("EV|")) {
                String[] p = ln.split("\\|", -1);
                if (p.length >= 8) {
                    RootEvNode n = new RootEvNode();
                    n.path = p[1].trim();
                    n.bus = parseHexSafe(p[2]);
                    n.vid = parseHexSafe(p[3]);
                    n.pid = parseHexSafe(p[4]);
                    n.hasRel = isNonZeroHexMask(p[5]);
                    n.hasAbs = isNonZeroHexMask(p[6]);
                    n.name = p[7].trim();
                    if (isKnownVidPidOrName(n.vid, n.pid, n.name)) {
                        knownNodes.add(n);
                    } else if (n.bus == 3 && n.vid != 0) {
                        // Ignore USB audio headset buttons unless no other device exists
                        String lnName = n.name.toLowerCase();
                        if (!lnName.contains("headset") && !lnName.contains("audio") && !lnName.contains("consumer")) {
                            usbNodes.add(n);
                        }
                    }
                }
            }
        }

        if (!isRoot) {
            sStatusText = "未获取到 Root（KSU 刚授权请彻底重启本 App；无 Root 请用下方 DLL 模式）";
            Log.w(TAG, "Root evdev connect aborted: no su/root access");
            return;
        }

        List<RootEvNode> targets = !knownNodes.isEmpty() ? knownNodes : usbNodes;
        if (targets.isEmpty()) {
            sStatusText = "Root 已就绪，但未检测到外接 USB 键鼠手台 (请检查 OTG 线/供电)";
            Log.i(TAG, "Root probe OK (evSize=" + evSize + "), but 0 external USB input nodes found");
            return;
        }

        sRunning = true;
        sPacketCount = 0;
        sConnectedVid = targets.get(0).vid;
        sConnectedPid = targets.get(0).pid;
        sDeviceName = targets.get(0).name.length() > 0
                ? targets.get(0).name
                : String.format("USB %04X:%04X", sConnectedVid, sConnectedPid);

        int started = 0;
        final int frameSize = evSize;
        for (int i = 0; i < targets.size() && started < 4; i++) {
            final RootEvNode node = targets.get(i);
            // Validate path strictly (/dev/input/eventN) before passing to su
            if (!node.path.matches("/dev/input/event[0-9]+")) continue;
            if (node.hasAbs) probeRootAbsRange(node);
            try {
                final Process proc = spawnSuProcess("cat " + node.path);
                sRootProcs.add(proc);
                Thread th = new Thread(new Runnable() {
                    @Override
                    public void run() {
                        android.os.Process.setThreadPriority(android.os.Process.THREAD_PRIORITY_URGENT_DISPLAY);
                        readRootEvdevLoop(proc.getInputStream(), frameSize, node);
                    }
                }, "AkariRootEv-" + node.path);
                th.setDaemon(true);
                th.start();
                sReaderThreads.add(th);
                started++;
                Log.i(TAG, String.format("Root evdev reader started: %s (%04X:%04X rel=%b abs=%b name=%s)",
                        node.path, node.vid, node.pid, node.hasRel, node.hasAbs, node.name));
            } catch (Throwable t) {
                Log.w(TAG, "Failed to open root evdev " + node.path + ": " + t.getMessage());
            }
        }

        if (started == 0) {
            disconnect();
            sStatusText = "Root 打开输入节点失败";
            return;
        }

        sConnected = true;
        sRootConnected = true;
        sStatusText = "Root 直读: " + sDeviceName + " (" + started + "口)";
    }

    private static void readRootEvdevLoop(java.io.InputStream in, int frameSize, RootEvNode node) {
        byte[] buf = new byte[frameSize];
        int typeOff = (frameSize == 24) ? 16 : 8;
        int codeOff = (frameSize == 24) ? 18 : 10;
        int valOff  = (frameSize == 24) ? 20 : 12;
        int targetAbsCode = node.absCode;
        int absMin = (node.absMax > node.absMin) ? node.absMin : Integer.MAX_VALUE;
        int absMax = (node.absMax > node.absMin) ? node.absMax : Integer.MIN_VALUE;
        int loggedEvents = 0;

        try {
            while (sRunning) {
                int got = 0;
                while (got < frameSize) {
                    int n = in.read(buf, got, frameSize - got);
                    if (n <= 0) return;
                    got += n;
                }
                int type = (buf[typeOff] & 0xFF) | ((buf[typeOff + 1] & 0xFF) << 8);
                int code = (buf[codeOff] & 0xFF) | ((buf[codeOff + 1] & 0xFF) << 8);
                int val  = (buf[valOff] & 0xFF)
                        | ((buf[valOff + 1] & 0xFF) << 8)
                        | ((buf[valOff + 2] & 0xFF) << 16)
                        | ((buf[valOff + 3] & 0xFF) << 24);

                if (type != 0 && loggedEvents < 6) {
                    loggedEvents++;
                    Log.i(TAG, String.format("RootEv %s: type=%d code=%d val=%d (absCode=%d [%d..%d])",
                            node.path, type, code, val, targetAbsCode, absMin, absMax));
                }

                if (type == 2) { // EV_REL
                    if (code == 0 || code == 1 || code == 7) { // REL_X / REL_Y / REL_DIAL
                        if (val != 0) {
                            synchronized (LOCK) {
                                sHasAbsLever = false;
                                sAccumDeltaX += (float) val;
                            }
                            sPacketCount++;
                        }
                    }
                } else if (type == 3) { // EV_ABS (supports any lever axis code: ABS_X/Y/Z/RX/WHEEL/MT_X!)
                    if (targetAbsCode < 0) {
                        targetAbsCode = code;
                    }
                    if (code == targetAbsCode) {
                        if (absMin == Integer.MAX_VALUE) {
                            absMin = val;
                            absMax = val;
                        } else {
                            if (val < absMin) absMin = val;
                            if (val > absMax) absMax = val;
                        }
                        int span = absMax - absMin;
                        if (span > 0) {
                            float norm = ((float) (val - absMin) / (float) span) * 2.0f - 1.0f;
                            if (norm < -1.0f) norm = -1.0f;
                            if (norm > 1.0f) norm = 1.0f;
                            synchronized (LOCK) {
                                sHasAbsLever = true;
                                sAbsLeverNorm = norm;
                            }
                        }
                        sPacketCount++;
                    }
                } else if (type == 1) { // EV_KEY
                    int uk = linuxKeyToUnityKey(code);
                    if (uk > 0 && uk < 512) {
                        boolean down = (val != 0);
                        if (down && !sUnityKeys[uk]) sLastPressedUnityKey = uk;
                        sUnityKeys[uk] = down;
                        sPacketCount++;
                    } else if (code >= 0x120 && code <= 0x13F) {
                        int bit = 1 << (code - 0x120);
                        synchronized (LOCK) {
                            if (val != 0) sGamepadButtonMask |= bit;
                            else sGamepadButtonMask &= ~bit;
                        }
                        sPacketCount++;
                    }
                }
            }
        } catch (Throwable ignored) {
        }
    }

    private static int linuxKeyToUnityKey(int code) {
        switch (code) {
            case 1: return 27;   // KEY_ESC
            case 2: return 49;   // 1
            case 3: return 50;   // 2
            case 4: return 51;   // 3
            case 5: return 52;   // 4
            case 6: return 53;   // 5
            case 7: return 54;   // 6
            case 8: return 55;   // 7
            case 9: return 56;   // 8
            case 10: return 57;  // 9
            case 11: return 48;  // 0
            case 12: return 45;  // -
            case 13: return 61;  // =
            case 14: return 8;   // Backspace
            case 15: return 9;   // Tab
            case 16: return 113; // Q
            case 17: return 119; // W
            case 18: return 101; // E
            case 19: return 114; // R
            case 20: return 116; // T
            case 21: return 121; // Y
            case 22: return 117; // U
            case 23: return 105; // I
            case 24: return 111; // O
            case 25: return 112; // P
            case 26: return 91;  // [
            case 27: return 93;  // ]
            case 28: return 13;  // Enter
            case 29: return 306; // LeftControl
            case 30: return 97;  // A
            case 31: return 115; // S
            case 32: return 100; // D
            case 33: return 102; // F
            case 34: return 103; // G
            case 35: return 104; // H
            case 36: return 106; // J
            case 37: return 107; // K
            case 38: return 108; // L
            case 39: return 59;  // ;
            case 40: return 39;  // '
            case 41: return 96;  // `
            case 42: return 304; // LeftShift
            case 43: return 92;  // \
            case 44: return 122; // Z
            case 45: return 120; // X
            case 46: return 99;  // C
            case 47: return 118; // V
            case 48: return 98;  // B
            case 49: return 110; // N
            case 50: return 109; // M
            case 51: return 44;  // ,
            case 52: return 46;  // .
            case 53: return 47;  // /
            case 54: return 303; // RightShift
            case 56: return 308; // LeftAlt
            case 57: return 32;  // Space
            case 59: return 282; // F1
            case 60: return 283; // F2
            case 61: return 284; // F3
            case 62: return 285; // F4
            case 97: return 305; // RightControl
            case 100: return 307;// RightAlt
            case 103: return 273;// UpArrow
            case 105: return 276;// LeftArrow
            case 106: return 275;// RightArrow
            case 108: return 274;// DownArrow
            default: return 0;
        }
    }

    public static String getDeviceSummaryList(Activity activity) {
        if (activity == null) activity = sActivity;
        if (activity == null) return "无 Activity 上下文";
        try {
            UsbManager mgr = (UsbManager) activity.getSystemService(Context.USB_SERVICE);
            if (mgr == null) return "不支持 USB Host";
            HashMap<String, UsbDevice> map = mgr.getDeviceList();
            if (map == null || map.isEmpty()) return "未检测到任何 USB 设备";
            StringBuilder sb = new StringBuilder();
            for (UsbDevice d : map.values()) {
                if (sb.length() > 0) sb.append(" | ");
                boolean perm = mgr.hasPermission(d);
                sb.append(String.format("%04X:%04X %s (%d口,%s)",
                        d.getVendorId(), d.getProductId(), safeDevLabel(d), d.getInterfaceCount(),
                        perm ? "已授权" : "未授权"));
            }
            return sb.toString();
        } catch (Throwable t) {
            return "枚举失败: " + t.getMessage();
        }
    }

    // ---- Raw USB Pass-Through API for Custom C# Controller DLL Drivers (AkariControllerApi) ----

    public static boolean openRawDevice(Activity activity, int vid, int pid, int interfaceIndex) {
        if (activity == null) activity = sActivity;
        if (activity == null) return false;
        sActivity = activity;
        ensureReceiver(activity);
        try {
            UsbManager mgr = (UsbManager) activity.getSystemService(Context.USB_SERVICE);
            if (mgr == null) return false;
            HashMap<String, UsbDevice> map = mgr.getDeviceList();
            if (map == null || map.isEmpty()) return false;
            UsbDevice target = null;
            for (UsbDevice d : map.values()) {
                boolean vidOk = (vid == 0 || d.getVendorId() == vid);
                boolean pidOk = (pid == 0 || d.getProductId() == pid);
                if (vidOk && pidOk) { target = d; break; }
            }
            if (target == null) return false;
            int idx = Math.max(0, Math.min(interfaceIndex, target.getInterfaceCount() - 1));
            if (mgr.hasPermission(target)) {
                return openRawDeviceInternal(activity, target, idx);
            } else {
                sPendingRawVid = target.getVendorId();
                sPendingRawPid = target.getProductId();
                sPendingRawIntf = idx;
                requestUsbPermOnUiThread(activity, mgr, target);
                return false;
            }
        } catch (Throwable t) {
            Log.w(TAG, "openRawDevice err: " + t.getMessage());
            return false;
        }
    }

    private static boolean openRawDeviceInternal(Context ctx, UsbDevice dev, int interfaceIndex) {
        closeRawDevice();
        synchronized (RAW_LOCK) {
            try {
                UsbManager mgr = (UsbManager) ctx.getSystemService(Context.USB_SERVICE);
                if (mgr == null || dev == null || interfaceIndex < 0 || interfaceIndex >= dev.getInterfaceCount())
                    return false;
                UsbInterface intf = dev.getInterface(interfaceIndex);
                UsbDeviceConnection conn = mgr.openDevice(dev);
                if (conn == null) return false;
                if (!conn.claimInterface(intf, true)) {
                    conn.close();
                    return false;
                }
                UsbEndpoint inEp = null, outEp = null;
                for (int e = 0; e < intf.getEndpointCount(); e++) {
                    UsbEndpoint ep = intf.getEndpoint(e);
                    if (ep.getDirection() == UsbConstants.USB_DIR_IN && inEp == null) inEp = ep;
                    else if (ep.getDirection() == UsbConstants.USB_DIR_OUT && outEp == null) outEp = ep;
                }
                sRawConn = conn;
                sRawIntf = intf;
                sRawInEp = inEp;
                sRawOutEp = outEp;
                sRawVid = dev.getVendorId();
                sRawPid = dev.getProductId();
                sRawConnected = true;
                Log.i(TAG, String.format("Raw USB opened for Controller DLL: %04X:%04X intf=%d", sRawVid, sRawPid, interfaceIndex));
                return true;
            } catch (Throwable t) {
                Log.w(TAG, "openRawDeviceInternal err: " + t.getMessage());
                closeRawDevice();
                return false;
            }
        }
    }

    public static void closeRawDevice() {
        synchronized (RAW_LOCK) {
            sRawConnected = false;
            sRawVid = 0;
            sRawPid = 0;
            sRawInEp = null;
            sRawOutEp = null;
            if (sRawConn != null) {
                try { if (sRawIntf != null) sRawConn.releaseInterface(sRawIntf); } catch (Throwable ignored) {}
                try { sRawConn.close(); } catch (Throwable ignored) {}
                sRawConn = null;
                sRawIntf = null;
            }
        }
    }

    public static boolean isRawConnected() {
        return sRawConnected;
    }

    public static byte[] rawBulkRead(int maxLen, int timeoutMs) {
        synchronized (RAW_LOCK) {
            if (!sRawConnected || sRawConn == null || sRawInEp == null || maxLen <= 0) return null;
            byte[] buf = new byte[maxLen];
            int n = sRawConn.bulkTransfer(sRawInEp, buf, maxLen, timeoutMs);
            if (n <= 0) return null;
            if (n == maxLen) return buf;
            byte[] trimmed = new byte[n];
            System.arraycopy(buf, 0, trimmed, 0, n);
            return trimmed;
        }
    }

    public static int rawBulkWrite(byte[] data, int timeoutMs) {
        synchronized (RAW_LOCK) {
            if (!sRawConnected || sRawConn == null || sRawOutEp == null || data == null) return -1;
            return sRawConn.bulkTransfer(sRawOutEp, data, data.length, timeoutMs);
        }
    }

    public static int rawControlTransfer(int reqType, int req, int val, int idx, byte[] buf, int timeoutMs) {
        synchronized (RAW_LOCK) {
            if (!sRawConnected || sRawConn == null) return -1;
            int len = (buf != null) ? buf.length : 0;
            return sRawConn.controlTransfer(reqType, req, val, idx, buf, len, timeoutMs);
        }
    }
}
