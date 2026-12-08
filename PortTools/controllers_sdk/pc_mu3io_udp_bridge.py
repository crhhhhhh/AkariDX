#!/usr/bin/env python3
"""
AkariDX PC Controller -> Android UDP Bridge (500Hz low-latency)

Supports TWO modes so EVERY PC arcade controller works with AkariDX on Android:
  1. --dll <path\\to\\mu3io.dll>
       Loads ANY Windows PC native mu3io.dll (Yuancon IO, DJDAO ONTROLLER, DIY RP2040, etc.)
       and forwards mu3_io_poll() -> opbtns/gamebtns/lever at 500Hz.
  2. --kb-mouse  (PERFECT FOR 源 ONGEKI Lite / Yuancon ONGEKI Lite 键鼠模式 — ZERO DLL NEEDED!)
       Reads Windows keyboard keys (GetAsyncKeyState) + Raw Input mouse X axis (WM_INPUT)
       directly on Windows and forwards full 10 keys + lever at 500Hz to UdpMu3ioController.dll!
  3. --demo
       Synthetic lever + button sweep test to verify Wi-Fi connectivity.

Usage:
    # 源 ONGEKI Lite (键鼠模式，无需 mu3io.dll，直接插电脑运行!):
    python pc_mu3io_udp_bridge.py --kb-mouse --host 192.168.123.141

    # 任意 PC 原生 mu3io.dll:
    python pc_mu3io_udp_bridge.py --dll path\\to\\mu3io.dll --host 192.168.123.141

    # 自定义源 Lite 键位 (顺序: LW,L1,L2,L3,R1,R2,R3,RW,LM,RM):
    python pc_mu3io_udp_bridge.py --kb-mouse --host 192.168.123.141 --keys "A,S,D,F,H,J,K,L,Q,P" --sens 1.0
"""

import argparse
import ctypes
from ctypes import wintypes
import math
import os
import platform
import socket
import struct
import sys
import threading
import time


def detect_pe_arch(dll_path: str) -> str:
    try:
        with open(dll_path, "rb") as f:
            hdr = f.read(512)
        if len(hdr) < 64 or hdr[:2] != b"MZ":
            return "unknown"
        pe_off = struct.unpack_from("<I", hdr, 0x3C)[0]
        if pe_off + 6 <= len(hdr) and hdr[pe_off:pe_off + 4] == b"PE\x00\x00":
            machine = struct.unpack_from("<H", hdr, pe_off + 4)[0]
            if machine == 0x014C:
                return "32-bit (x86)"
            if machine == 0x8664:
                return "64-bit (x64)"
    except Exception:
        pass
    return "unknown"


def load_mu3io(dll_path: str):
    if not os.path.isfile(dll_path):
        print(f"[Error] mu3io DLL not found: {dll_path}")
        sys.exit(1)

    dll_arch = detect_pe_arch(dll_path)
    py_bits = struct.calcsize("P") * 8
    print(f"[Bridge] DLL: {dll_path} ({dll_arch}) | Python: {py_bits}-bit ({platform.architecture()[0]})")

    dll_dir = os.path.dirname(os.path.abspath(dll_path))
    if hasattr(os, "add_dll_directory"):
        try:
            os.add_dll_directory(dll_dir)
        except Exception:
            pass

    try:
        lib = ctypes.CDLL(os.path.abspath(dll_path))
    except OSError as exc:
        print(f"[Error] Failed to load DLL: {exc}")
        if "32-bit" in dll_arch and py_bits == 64:
            print("[Hint] Your mu3io.dll is 32-bit (x86), but you are running 64-bit Python.")
            print("       Install/run 32-bit Python (e.g., py -3-32 pc_mu3io_udp_bridge.py ...).")
        elif "64-bit" in dll_arch and py_bits == 32:
            print("[Hint] Your mu3io.dll is 64-bit (x64), but you are running 32-bit Python.")
            print("       Run with 64-bit Python (e.g., py -3-64 pc_mu3io_udp_bridge.py ...).")
        sys.exit(1)

    def bind(name, argtypes, restype, required=True):
        fn = getattr(lib, name, None)
        if fn is None:
            if required:
                print(f"[Error] Required export '{name}' not found in {dll_path}")
                sys.exit(1)
            return None
        fn.argtypes = argtypes
        fn.restype = restype
        return fn

    api = {
        "init": bind("mu3_io_init", [], ctypes.c_uint32, required=True),
        "poll": bind("mu3_io_poll", [], ctypes.c_uint32, required=True),
        "get_opbtns": bind("mu3_io_get_opbtns", [ctypes.POINTER(ctypes.c_uint8)], None, required=False),
        "get_gamebtns": bind(
            "mu3_io_get_gamebtns",
            [ctypes.POINTER(ctypes.c_uint8), ctypes.POINTER(ctypes.c_uint8)],
            None,
            required=True,
        ),
        "get_lever": bind("mu3_io_get_lever", [ctypes.POINTER(ctypes.c_int16)], None, required=True),
    }

    hr = api["init"]()
    if hr != 0:
        print(f"[Warning] mu3_io_init() returned 0x{hr:08X} (continuing anyway — check USB/config if no input)")
    else:
        print("[Bridge] mu3_io_init() OK!")
    return api


# ==================== Windows Raw Input KB+Mouse Reader (Yuancon ONGEKI Lite) ====================

VK_MAP = {
    "LSHIFT": 0xA0, "RSHIFT": 0xA1, "SHIFT": 0x10,
    "LCTRL": 0xA2, "RCTRL": 0xA3, "CTRL": 0x11,
    "LALT": 0xA4, "RALT": 0xA5, "ALT": 0x12,
    "SPACE": 0x20, "ENTER": 0x0D, "TAB": 0x09, "ESC": 0x1B,
    "LEFT": 0x25, "UP": 0x26, "RIGHT": 0x27, "DOWN": 0x28,
    "F1": 0x70, "F2": 0x71, "F3": 0x72, "F4": 0x73,
    "SEMICOLON": 0xBA, ";": 0xBA, ",": 0xBC, ".": 0xBE, "/": 0xBF,
    "[": 0xDB, "]": 0xDD, "-": 0xBD, "=": 0xBB, "'": 0xDE,
}


def parse_vk(name: str) -> int:
    s = name.strip().upper()
    if not s or s == "NONE":
        return 0
    if s in VK_MAP:
        return VK_MAP[s]
    if len(s) == 1 and ("A" <= s <= "Z" or "0" <= s <= "9"):
        return ord(s)
    if s.startswith("0X"):
        return int(s, 16)
    raise ValueError(f"Unknown key name: {name}")


class WindowsRawKbMouseReader:
    """Zero-dependency Windows Raw Input mouse-X + GetAsyncKeyState reader for 源 ONGEKI Lite."""

    def __init__(self, key_list, sensitivity: float = 1.0, invert: bool = False):
        if os.name != "nt":
            raise RuntimeError("--kb-mouse mode requires Windows")
        self.user32 = ctypes.windll.user32
        self.kernel32 = ctypes.windll.kernel32
        self.vks = [parse_vk(k) for k in key_list]
        if len(self.vks) < 10:
            raise ValueError("Provide 10 keys: LW,L1,L2,L3,R1,R2,R3,RW,LM,RM")
        self.sens = sensitivity
        self.sign = -1.0 if invert else 1.0
        self.lever_norm = 0.0
        self._lock = threading.Lock()
        self._dx_accum = 0
        self._raw_events = 0
        self._stop = False
        self._hwnd = None
        self._thread = threading.Thread(target=self._raw_mouse_loop, daemon=True)
        self._thread.start()

    def _raw_mouse_loop(self):
        user32 = self.user32
        kernel32 = self.kernel32

        WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_ssize_t, wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM)

        class WNDCLASSEXW(ctypes.Structure):
            _fields_ = [
                ("cbSize", wintypes.UINT), ("style", wintypes.UINT), ("lpfnWndProc", WNDPROC),
                ("cbClsExtra", ctypes.c_int), ("cbWndExtra", ctypes.c_int), ("hInstance", wintypes.HINSTANCE),
                ("hIcon", wintypes.HICON), ("hCursor", wintypes.HANDLE), ("hbrBackground", wintypes.HBRUSH),
                ("lpszMenuName", wintypes.LPCWSTR), ("lpszClassName", wintypes.LPCWSTR), ("hIconSm", wintypes.HICON),
            ]

        class RAWINPUTDEVICE(ctypes.Structure):
            _fields_ = [
                ("usUsagePage", wintypes.USHORT), ("usUsage", wintypes.USHORT),
                ("dwFlags", wintypes.DWORD), ("hwndTarget", wintypes.HWND),
            ]

        class RAWINPUTHEADER(ctypes.Structure):
            _fields_ = [
                ("dwType", wintypes.DWORD), ("dwSize", wintypes.DWORD),
                ("hDevice", wintypes.HANDLE), ("wParam", wintypes.WPARAM),
            ]

        class RAWMOUSE(ctypes.Structure):
            _fields_ = [
                ("usFlags", wintypes.USHORT), ("usButtonFlags", wintypes.USHORT),
                ("usButtonData", wintypes.USHORT), ("ulRawButtons", wintypes.ULONG),
                ("lLastX", wintypes.LONG), ("lLastY", wintypes.LONG),
                ("ulExtraInformation", wintypes.ULONG),
            ]

        class RAWINPUT_MOUSE(ctypes.Structure):
            _fields_ = [("header", RAWINPUTHEADER), ("mouse", RAWMOUSE)]

        WM_INPUT = 0x00FF
        RID_INPUT = 0x10000003
        RIDEV_INPUTSINK = 0x00000100
        RIM_TYPEMOUSE = 0

        user32.DefWindowProcW.argtypes = [wintypes.HWND, wintypes.UINT, wintypes.WPARAM, wintypes.LPARAM]
        user32.DefWindowProcW.restype = ctypes.c_ssize_t

        buf = (ctypes.c_ubyte * 128)()
        buf_sz = wintypes.UINT(128)
        hdr_sz = ctypes.sizeof(RAWINPUTHEADER)

        def wnd_proc(hwnd, msg, wparam, lparam):
            if msg == WM_INPUT:
                buf_sz.value = 128
                res = user32.GetRawInputData(
                    ctypes.c_void_p(lparam), RID_INPUT, ctypes.byref(buf), ctypes.byref(buf_sz), hdr_sz
                )
                if res != 0xFFFFFFFF and res >= ctypes.sizeof(RAWINPUT_MOUSE):
                    ri = ctypes.cast(ctypes.byref(buf), ctypes.POINTER(RAWINPUT_MOUSE)).contents
                    if ri.header.dwType == RIM_TYPEMOUSE and ri.mouse.lLastX != 0:
                        with self._lock:
                            self._dx_accum += int(ri.mouse.lLastX)
                            self._raw_events += 1
                return 0
            return user32.DefWindowProcW(hwnd, msg, wparam, lparam)

        cb = WNDPROC(wnd_proc)
        hinst = kernel32.GetModuleHandleW(None)
        cls_name = f"AkariRawMouse_{os.getpid()}"
        wc = WNDCLASSEXW()
        wc.cbSize = ctypes.sizeof(WNDCLASSEXW)
        wc.lpfnWndProc = cb
        wc.hInstance = hinst
        wc.lpszClassName = cls_name
        user32.RegisterClassExW(ctypes.byref(wc))

        HWND_MESSAGE = wintypes.HWND(-3)
        hwnd = user32.CreateWindowExW(0, cls_name, "AkariRawMouse", 0, 0, 0, 0, 0, HWND_MESSAGE, None, hinst, None)
        self._hwnd = hwnd

        rid = RAWINPUTDEVICE(0x01, 0x02, RIDEV_INPUTSINK, hwnd)
        if not user32.RegisterRawInputDevices(ctypes.byref(rid), 1, ctypes.sizeof(RAWINPUTDEVICE)):
            print("[Warning] RegisterRawInputDevices failed — mouse lever may not respond.")

        msg = wintypes.MSG()
        while not self._stop and user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            user32.TranslateMessage(ctypes.byref(msg))
            user32.DispatchMessageW(ctypes.byref(msg))

    def _down(self, vk: int) -> bool:
        return vk != 0 and bool(self.user32.GetAsyncKeyState(vk) & 0x8000)

    def poll(self):
        # Order: 0=LW, 1=L1, 2=L2, 3=L3, 4=R1, 5=R2, 6=R3, 7=RW, 8=LM, 9=RM
        left = 0
        right = 0
        op = 0
        if self._down(self.vks[0]): left |= 0x08   # LW
        if self._down(self.vks[1]): left |= 0x01   # L1
        if self._down(self.vks[2]): left |= 0x02   # L2
        if self._down(self.vks[3]): left |= 0x04   # L3
        if self._down(self.vks[4]): right |= 0x01  # R1
        if self._down(self.vks[5]): right |= 0x02  # R2
        if self._down(self.vks[6]): right |= 0x04  # R3
        if self._down(self.vks[7]): right |= 0x08  # RW
        if self._down(self.vks[8]): left |= 0x10   # LM
        if self._down(self.vks[9]): right |= 0x10  # RM
        if self._down(0x70): op |= 0x01            # F1 = TEST
        if self._down(0x71): op |= 0x02            # F2 = SERVICE
        if self._down(0x20): self.lever_norm = 0.0 # Space = recenter lever

        with self._lock:
            dx = self._dx_accum
            self._dx_accum = 0
        if dx != 0:
            self.lever_norm = max(-1.0, min(1.0, self.lever_norm + (dx / 320.0) * self.sens * self.sign))

        lever_i16 = int(max(-32767, min(32767, round(self.lever_norm * 32767.0))))
        return op, left, right, lever_i16

    def close(self):
        self._stop = True
        if self._hwnd:
            try:
                self.user32.PostMessageW(self._hwnd, 0x0012, 0, 0)  # WM_QUIT
            except Exception:
                pass


def format_buttons(op: int, left: int, right: int) -> str:
    names = []
    if left & 0x08: names.append("LW")
    if left & 0x01: names.append("L1")
    if left & 0x02: names.append("L2")
    if left & 0x04: names.append("L3")
    if right & 0x01: names.append("R1")
    if right & 0x02: names.append("R2")
    if right & 0x04: names.append("R3")
    if right & 0x08: names.append("RW")
    if left & 0x10: names.append("LM")
    if right & 0x10: names.append("RM")
    if op & 0x01: names.append("TEST")
    if op & 0x02: names.append("SVC")
    return " ".join(names) if names else "-"


def main():
    parser = argparse.ArgumentParser(description="Forward PC mu3io.dll or KB+Mouse controller (Yuancon Lite) to AkariDX Android over UDP")
    parser.add_argument("--dll", help="Path to Windows mu3io.dll")
    parser.add_argument("--kb-mouse", action="store_true", help="Read Windows keyboard + Raw Input mouse X lever (for Yuancon ONGEKI Lite, no DLL needed!)")
    parser.add_argument("--keys", default="A,S,D,F,H,J,K,L,Q,P", help="10 keys for --kb-mouse: LW,L1,L2,L3,R1,R2,R3,RW,LM,RM (default: A,S,D,F,H,J,K,L,Q,P)")
    parser.add_argument("--sens", type=float, default=1.0, help="Lever sensitivity for --kb-mouse (default: 1.0)")
    parser.add_argument("--invert", action="store_true", help="Invert lever direction in --kb-mouse mode")
    parser.add_argument("--host", required=True, help="Android device LAN IP address (e.g. 192.168.123.141)")
    parser.add_argument("--port", type=int, default=19880, help="Target UDP port (default: 19880)")
    parser.add_argument("--hz", type=int, default=500, help="Polling & send rate in Hz (default: 500)")
    parser.add_argument("--demo", action="store_true", help="Send synthetic sine-wave lever + button sweep test")
    args = parser.parse_args()

    if not args.demo and not args.dll and not args.kb_mouse:
        parser.error("Provide --kb-mouse (for Yuancon Lite), --dll path\\to\\mu3io.dll, or --demo")

    api = None
    kbm = None
    if args.kb_mouse:
        key_list = [k.strip() for k in args.keys.split(",")]
        kbm = WindowsRawKbMouseReader(key_list, sensitivity=args.sens, invert=args.invert)
        print(f"[Bridge] KB+Mouse Raw Input mode active! Keys={key_list} sens={args.sens} (Space=recenter, F1=TEST, F2=SVC)")
    elif not args.demo:
        api = load_mu3io(args.dll)

    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    target = (args.host, args.port)
    period = 1.0 / max(30, min(2000, args.hz))

    op = ctypes.c_uint8(0)
    left = ctypes.c_uint8(0)
    right = ctypes.c_uint8(0)
    lever = ctypes.c_int16(0)

    print(f"[Bridge] Streaming to {args.host}:{args.port} at {args.hz} Hz (Ctrl+C to stop)...")
    t0 = time.perf_counter()
    last_print = 0.0
    sent = 0

    try:
        while True:
            t_loop = time.perf_counter()
            if args.demo:
                elapsed = t_loop - t0
                op_v = 0
                step = int(elapsed * 4.0) % 10
                left_v = [0x08, 0x01, 0x02, 0x04, 0, 0, 0, 0, 0x10, 0][step]
                right_v = [0, 0, 0, 0, 0x01, 0x02, 0x04, 0x08, 0, 0x10][step]
                lever_v = int(math.sin(elapsed * 2.2) * 30000)
            elif kbm is not None:
                op_v, left_v, right_v, lever_v = kbm.poll()
            else:
                api["poll"]()
                if api["get_opbtns"] is not None:
                    api["get_opbtns"](ctypes.byref(op))
                api["get_gamebtns"](ctypes.byref(left), ctypes.byref(right))
                api["get_lever"](ctypes.byref(lever))
                op_v, left_v, right_v, lever_v = op.value, left.value, right.value, lever.value

            # Tagged 9-byte packet: 'MU3' + ver(1) + op + left + right + int16 lever
            pkt = struct.pack("<4sBBBh", b"MU3\x01", op_v, left_v, right_v, lever_v)
            sock.sendto(pkt, target)
            sent += 1

            if t_loop - last_print >= 0.10:
                last_print = t_loop
                btn_str = format_buttons(op_v, left_v, right_v)
                sys.stdout.write(
                    f"\r[TX {sent:7d}] Lever={lever_v:+6d} ({lever_v/32767.0:+5.2f}) | Btns={btn_str:<24s}"
                )
                sys.stdout.flush()

            sleep_s = period - (time.perf_counter() - t_loop)
            if sleep_s > 0.0005:
                time.sleep(sleep_s)
    except KeyboardInterrupt:
        sock.sendto(struct.pack("<4sBBBh", b"MU3\x01", 0, 0, 0, 0), target)
        print("\n[Bridge] Stopped cleanly.")
    finally:
        if kbm is not None:
            kbm.close()
        sock.close()


if __name__ == "__main__":
    main()
