// AkariDX Official Managed mu3io Controller Driver: UDP Bridge Receiver
//
// Receives 500Hz controller state packets from pc_mu3io_udp_bridge.py (or any custom sender)
// so ANY Windows PC native mu3io.dll arcade controller can drive AkariDX on Android!
//
// Packet formats supported:
//   - Raw 5-byte packet:    [opbtn, left, right, leverLo, leverHi]
//   - Tagged 9-byte packet: ['M', 'U', '3', 0x01, opbtn, left, right, leverLo, leverHi]
//
// Bitmasks (standard segatools mu3io ABI):
//   opbtn : 0x01=TEST, 0x02=SERVICE
//   left  : 0x01=L1, 0x02=L2, 0x04=L3, 0x08=LW(Left Wall), 0x10=L-MENU
//   right : 0x01=R1, 0x02=R2, 0x04=R3, 0x08=RW(Right Wall), 0x10=R-MENU
//   lever : signed int16 little-endian (-32768 .. +32767)
//
// Compile (C# 3.0 / .NET 3.5 compatible, zero external references):
//   gmcs -target:library -out:UdpMu3ioController.dll UdpMu3ioController.cs

using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;

public static class UdpMu3ioController
{
    private const int DefaultPort = 19880;
    private const long StaleTimeoutTicks = 15000000L; // 1.5s safety release if sender disconnects

    private static UdpClient _udp;
    private static Thread _thread;
    private static volatile bool _running;
    private static int _listenPort = DefaultPort;

    private static volatile byte _op;
    private static volatile byte _left;
    private static volatile byte _right;
    private static volatile int _lever;
    private static volatile int _packets;
    private static long _lastPacketTicks;
    private static string _lastSender = "";
    private static string _lastError = "";

    public static uint mu3_io_init()
    {
        mu3_io_close();
        _listenPort = LoadConfiguredPort();
        _op = 0;
        _left = 0;
        _right = 0;
        _lever = 0;
        _packets = 0;
        _lastPacketTicks = 0;
        _lastSender = "";
        _lastError = "";

        try
        {
            _udp = new UdpClient(_listenPort);
            _udp.Client.ReceiveTimeout = 200;
            _udp.Client.ReceiveBufferSize = 65536;
            _running = true;
            _thread = new Thread(ReceiveLoop);
            _thread.IsBackground = true;
            _thread.Name = "AkariUdpMu3io";
            _thread.Start();
            return 0u;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            mu3_io_close();
            return 1u;
        }
    }

    private static int LoadConfiguredPort()
    {
        try
        {
            string cfg = "/sdcard/AkariDX/controllers/udp_mu3io.ini";
            if (File.Exists(cfg))
            {
                string[] lines = File.ReadAllLines(cfg);
                for (int i = 0; i < lines.Length; i++)
                {
                    string ln = lines[i].Trim();
                    if (ln.StartsWith("port=", StringComparison.OrdinalIgnoreCase))
                    {
                        int p;
                        if (int.TryParse(ln.Substring(5).Trim(), out p) && p >= 1024 && p <= 65535)
                            return p;
                    }
                }
            }
        }
        catch { }
        return DefaultPort;
    }

    private static void ReceiveLoop()
    {
        IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
        while (_running)
        {
            try
            {
                UdpClient client = _udp;
                if (client == null) break;
                byte[] d = client.Receive(ref ep);
                if (d == null) continue;

                int off = -1;
                if (d.Length >= 9 && d[0] == (byte)'M' && d[1] == (byte)'U' && d[2] == (byte)'3' && d[3] == 1)
                {
                    off = 4;
                }
                else if (d.Length >= 5)
                {
                    off = 0;
                }

                if (off >= 0)
                {
                    _op = d[off];
                    _left = d[off + 1];
                    _right = d[off + 2];
                    _lever = (short)(d[off + 3] | (d[off + 4] << 8));
                    _packets++;
                    Interlocked.Exchange(ref _lastPacketTicks, DateTime.UtcNow.Ticks);
                    if (ep != null && ep.Address != null)
                        _lastSender = ep.Address.ToString();
                }
            }
            catch (SocketException)
            {
                // ReceiveTimeout or socket closed on shutdown
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
            }
        }
    }

    public static uint mu3_io_poll()
    {
        long last = Interlocked.Read(ref _lastPacketTicks);
        if (last != 0 && (DateTime.UtcNow.Ticks - last) > StaleTimeoutTicks)
        {
            // Release stuck buttons cleanly if PC sender stops transmitting
            _op = 0;
            _left = 0;
            _right = 0;
        }
        return 0u;
    }

    public static void mu3_io_get_opbtns(out byte opbtn)
    {
        opbtn = _op;
    }

    public static void mu3_io_get_gamebtns(out byte left, out byte right)
    {
        left = _left;
        right = _right;
    }

    public static void mu3_io_get_lever(out short pos)
    {
        pos = (short)_lever;
    }

    public static void mu3_io_led_set_colors(byte board, byte[] rgb)
    {
        // Reserved for future UDP LED feedback back to PC controller
    }

    public static string GetStatus()
    {
        if (!string.IsNullOrEmpty(_lastError))
            return "UDP :" + _listenPort + " 失败(" + _lastError + ")";
        if (_packets > 0 && !string.IsNullOrEmpty(_lastSender))
            return "UDP :" + _listenPort + " · " + _lastSender + " (" + _packets + "包)";
        return "UDP :" + _listenPort + " 等待 PC 转发";
    }

    public static void mu3_io_close()
    {
        _running = false;
        try { if (_udp != null) _udp.Close(); } catch { }
        _udp = null;
        try
        {
            if (_thread != null && _thread.IsAlive)
                _thread.Join(300);
        }
        catch { }
        _thread = null;
        _op = 0;
        _left = 0;
        _right = 0;
    }
}
