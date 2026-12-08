#!/usr/bin/env python3
"""
AkariDX PC mu3io.dll -> Android UDP Bridge (500Hz low-latency)

Loads ANY Windows PC native mu3io.dll (Yuancon, DJDAO ONTROLLER, DIY RP2040/Arduino, etc.)
and forwards its buttons + lever state over Wi-Fi LAN (or USB tethering) to
UdpMu3ioController.dll running inside AkariDX on Android.

Usage:
    python pc_mu3io_udp_bridge.py --dll path\\to\\mu3io.dll --host 192.168.1.100
    python pc_mu3io_udp_bridge.py --dll mu3io.dll --host 192.168.1.100 --port 19880 --hz 500
    python pc_mu3io_udp_bridge.py --demo --host 192.168.1.100   # Sweep test without physical DLL

Note:
    Match your Python bitness with your mu3io.dll (32-bit DLL requires 32-bit Python;
    64-bit DLL requires 64-bit Python).
"""

import argparse
import ctypes
import math
import os
import platform
import socket
import struct
import sys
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
    parser = argparse.ArgumentParser(description="Forward PC Windows mu3io.dll controller to AkariDX Android over UDP")
    parser.add_argument("--dll", help="Path to Windows mu3io.dll")
    parser.add_argument("--host", required=True, help="Android device LAN IP address (e.g. 192.168.1.100)")
    parser.add_argument("--port", type=int, default=19880, help="Target UDP port (default: 19880)")
    parser.add_argument("--hz", type=int, default=500, help="Polling & send rate in Hz (default: 500)")
    parser.add_argument("--demo", action="store_true", help="Send synthetic sine-wave lever + button sweep test")
    args = parser.parse_args()

    if not args.demo and not args.dll:
        parser.error("Provide --dll path\\to\\mu3io.dll (or --demo for connectivity testing)")

    api = None if args.demo else load_mu3io(args.dll)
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
        # Send final neutral release packet so Android releases all keys cleanly
        sock.sendto(struct.pack("<4sBBBh", b"MU3\x01", 0, 0, 0, 0), target)
        print("\n[Bridge] Stopped cleanly.")
    finally:
        sock.close()


if __name__ == "__main__":
    main()
