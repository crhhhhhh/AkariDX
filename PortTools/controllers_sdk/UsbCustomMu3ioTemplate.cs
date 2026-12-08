// AkariDX Custom USB Controller DLL Template (C# mu3io + Direct Android USB Host I/O)
//
// Use this template when building a driver for a custom USB vendor-protocol controller
// (non-HID bulk/interrupt endpoints, custom LED lighting packets, etc.).
//
// Compile (referencing OngekiAndroidShim.dll + UnityEngine.dll):
//   gmcs -target:library -r:OngekiAndroidShim.dll -r:UnityEngine.dll ^
//        -out:MyUsbMu3io.dll UsbCustomMu3ioTemplate.cs

using System;
using System.Threading;
using OngekiAndroidShim;

public static class MyUsbMu3ioController
{
    // Replace with your controller's USB Vendor ID, Product ID, and Interface index
    private const int TARGET_VID = 0x1973;
    private const int TARGET_PID = 0x2001;
    private const int TARGET_INTF = 0;

    private static Thread _thread;
    private static volatile bool _running;
    private static volatile byte _op, _left, _right;
    private static volatile int _lever;
    private static volatile int _packets;

    public static uint mu3_io_init()
    {
        mu3_io_close();
        AkariControllerApi.Log("Opening USB device VID=0x" + TARGET_VID.ToString("X4") + " PID=0x" + TARGET_PID.ToString("X4"));
        if (!AkariControllerApi.OpenUsbDevice(TARGET_VID, TARGET_PID, TARGET_INTF))
        {
            AkariControllerApi.Log("USB device not ready yet (permission prompt may be shown).");
            return 1u;
        }
        _running = true;
        _thread = new Thread(ReadLoop);
        _thread.IsBackground = true;
        _thread.Start();
        return 0u;
    }

    private static void ReadLoop()
    {
        while (_running && AkariControllerApi.IsUsbConnected())
        {
            byte[] buf = AkariControllerApi.UsbBulkRead(64, 50);
            if (buf != null && buf.Length >= 5)
            {
                // Example packet parser — customize for your hardware protocol:
                _op = buf[0];
                _left = buf[1];
                _right = buf[2];
                _lever = (short)(buf[3] | (buf[4] << 8));
                _packets++;
            }
        }
    }

    public static uint mu3_io_poll() { return 0u; }
    public static void mu3_io_get_opbtns(out byte opbtn) { opbtn = _op; }
    public static void mu3_io_get_gamebtns(out byte left, out byte right) { left = _left; right = _right; }
    public static void mu3_io_get_lever(out short pos) { pos = (short)_lever; }

    public static void mu3_io_led_set_colors(byte board, byte[] rgb)
    {
        if (rgb != null && AkariControllerApi.IsUsbConnected())
        {
            // Optional: write LED packet back to your controller's OUT endpoint
            // AkariControllerApi.UsbBulkWrite(packet, 20);
        }
    }

    public static string GetStatus()
    {
        return AkariControllerApi.IsUsbConnected()
            ? ("USB 已连 (" + _packets + "包)")
            : "USB 未连接";
    }

    public static void mu3_io_close()
    {
        _running = false;
        AkariControllerApi.CloseUsbDevice();
        try { if (_thread != null && _thread.IsAlive) _thread.Join(300); } catch { }
        _thread = null;
    }
}
