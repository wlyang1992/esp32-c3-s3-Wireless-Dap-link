#!/usr/bin/env python3
"""
ESP32-C3 Wireless DAPLink (elaphureLink TCP:3240) bridge for pyOCD.

Examples:
  # Check connection & read target core info (auto-reads IP from config.txt)
  python c3_pyocd.py info --target stm32h743iitx

  # Flash a .hex / .elf / .bin file over Wi-Fi
  python c3_pyocd.py flash app.hex --target stm32h743iitx --freq 10000000

  # Flash using a local Keil CMSIS-Pack (.pack) for any MCU (AT32 / GD32 / STM32H7)
  python c3_pyocd.py flash app.hex --target stm32h743iitx --pack path/to/Keil.STM32H7xx_DFP.pack

  # Start a wireless GDB server for VS Code Cortex-Debug / arm-none-eabi-gdb
  python c3_pyocd.py gdb --target stm32h743iitx --port 3333
"""

import argparse
import os
import socket
import struct
import sys
import time
from collections import deque

from pyocd.core.session import Session
from pyocd.flash.file_programmer import FileProgrammer
from pyocd.gdbserver.gdbserver import GDBServer
from pyocd.probe.cmsis_dap_probe import CMSISDAPProbe
from pyocd.probe.pydapaccess.dap_access_cmsis_dap import DAPAccessCMSISDAP
from pyocd.probe.pydapaccess.interface.interface import Interface

EL_HANDSHAKE_REQ = struct.pack(">III", 0x8A656C70, 0x00000000, 0x00000001)


class ElaphureTCPInterface(Interface):
    """pyOCD CMSIS-DAP Interface over elaphureLink TCP:3240."""

    def __init__(self, host: str, port: int = 3240):
        super().__init__()
        self._host = host
        self._port = port
        self._sock = None
        self._is_open = False
        self._packet_size = 1400
        self._packet_count = 1
        self._pending_reqs = deque()
        self.vid = 0x0D28
        self.pid = 0x0204
        self.vendor_name = "ESP32-C3 Wireless"
        self.product_name = "ESP32-C3 Wireless DAPLink"
        self.serial_number = f"c3dap_{host}:{port}"

    @property
    def is_bulk(self) -> bool:
        return True

    @staticmethod
    def get_all_connected_interfaces():
        return []

    def open(self):
        if self._is_open:
            return
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        s.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
        s.settimeout(5.0)
        s.connect((self._host, self._port))
        s.sendall(EL_HANDSHAKE_REQ)
        resp = self._recv_exact_from(s, 12)
        magic, cmd, _ver = struct.unpack(">III", resp)
        if magic != 0x8A656C70 or cmd != 0x00000000:
            s.close()
            raise RuntimeError(f"elaphureLink handshake failed: {resp.hex()}")
        s.settimeout(15.0)
        self._sock = s
        self._pending_reqs.clear()
        self._is_open = True

    def close(self):
        self._is_open = False
        if self._sock is not None:
            try:
                self._sock.close()
            except OSError:
                pass
            self._sock = None

    def set_packet_size(self, size):
        self._packet_size = size

    def get_packet_size(self):
        return self._packet_size

    def set_packet_count(self, count):
        self._packet_count = max(1, min(int(count), 8))

    def get_packet_count(self):
        return self._packet_count

    def get_serial_number(self):
        return self.serial_number

    def write(self, data):
        raw = bytes(data)
        self._pending_reqs.append(raw)
        self._sock.sendall(raw)

    def read(self):
        req = self._pending_reqs.popleft() if self._pending_reqs else b""
        if not req:
            return bytearray(self._sock.recv(self._packet_size))
        return bytearray(self._recv_dap_response(req))

    @staticmethod
    def _recv_exact_from(sock, n: int) -> bytes:
        buf = bytearray()
        while len(buf) < n:
            chunk = sock.recv(n - len(buf))
            if not chunk:
                raise ConnectionError("TCP connection closed by ESP32-C3")
            buf.extend(chunk)
        return bytes(buf)

    def _recv_exact(self, n: int) -> bytes:
        return self._recv_exact_from(self._sock, n)

    def _recv_single_response(self, req: bytes, offset: int = 0):
        cmd = req[offset]
        if cmd == 0x00:  # DAP_Info
            hdr = self._recv_exact(2)
            body = self._recv_exact(hdr[1]) if hdr[1] else b""
            return hdr + body, offset + 2
        if cmd in (0x01, 0x02, 0x03, 0x04, 0x08, 0x09, 0x10, 0x11, 0x12, 0x13):
            # Determine request length for 0x7F stepping
            req_lens = {
                0x01: 3, 0x02: 2, 0x03: 1, 0x04: 6, 0x08: 6,
                0x09: 3, 0x10: 7, 0x11: 5, 0x13: 2
            }
            if cmd == 0x12:
                bits = req[offset + 1]
                rlen = 2 + (((bits if bits else 256) + 7) // 8)
            else:
                rlen = req_lens[cmd]
            return self._recv_exact(2), offset + rlen
        if cmd == 0x0A:  # DAP_ResetTarget
            return self._recv_exact(3), offset + 1
        if cmd == 0x05:  # DAP_Transfer
            req_count = req[offset + 2]
            pos = offset + 3
            xfer_info = []  # (returns_word, is_ap_read)
            for _ in range(req_count):
                r = req[pos]
                pos += 1
                is_ap = bool(r & 0x01)
                is_read = bool(r & 0x02)
                is_match_val = bool(r & 0x10)
                if is_read:
                    if is_match_val:
                        pos += 4
                        xfer_info.append((False, False))
                    else:
                        xfer_info.append((True, is_ap))
                else:
                    pos += 4
                    xfer_info.append((False, False))
            hdr = self._recv_exact(3)
            resp_count = hdr[1]
            resp_val = hdr[2]
            words_expected = sum(1 for ret_w, _ in xfer_info[:resp_count] if ret_w)
            if resp_val != 1 and resp_count > 0:
                # If an error stopped DAP_Transfer while a posted AP read was pending,
                # the final RDBUFF word is omitted by CMSIS-DAP.
                post_read = False
                for ret_w, is_ap_r in xfer_info[:resp_count]:
                    if ret_w and is_ap_r:
                        post_read = True
                    else:
                        post_read = False
                if post_read and words_expected > 0:
                    words_expected -= 1
            body = self._recv_exact(words_expected * 4) if words_expected else b""
            return hdr + body, pos
        if cmd == 0x06:  # DAP_TransferBlock
            cnt = req[offset + 2] | (req[offset + 3] << 8)
            r = req[offset + 4]
            is_read = bool(r & 0x02)
            rlen = 5 if is_read else (5 + cnt * 4)
            hdr = self._recv_exact(4)
            resp_cnt = hdr[1] | (hdr[2] << 8)
            body = self._recv_exact(resp_cnt * 4) if (is_read and resp_cnt) else b""
            return hdr + body, offset + rlen
        if cmd == 0x1D:  # DAP_SWD_Sequence
            seq_cnt = req[offset + 1]
            pos = offset + 2
            rx_bytes = 0
            for _ in range(seq_cnt):
                info = req[pos]
                pos += 1
                cycles = info & 0x3F
                nbytes = ((cycles if cycles else 64) + 7) // 8
                if info & 0x80:
                    rx_bytes += nbytes
                else:
                    pos += nbytes
            hdr = self._recv_exact(2)
            body = self._recv_exact(rx_bytes) if (hdr[1] == 0 and rx_bytes) else b""
            return hdr + body, pos
        if cmd == 0x7F:  # DAP_ExecuteCommands
            hdr = self._recv_exact(2)
            num = hdr[1]
            out = bytearray(hdr)
            pos = offset + 2
            for _ in range(num):
                sub_resp, pos = self._recv_single_response(req, pos)
                out.extend(sub_resp)
            return bytes(out), pos
        # Fallback
        return self._sock.recv(self._packet_size), len(req)

    def _recv_dap_response(self, req: bytes) -> bytes:
        resp, _ = self._recv_single_response(req, 0)
        return resp


def load_default_ip() -> str:
    cfg = os.path.join(os.path.dirname(os.path.abspath(__file__)), "config.txt")
    if os.path.exists(cfg):
        with open(cfg, "r", encoding="utf-8", errors="ignore") as f:
            for line in f:
                line = line.strip()
                if line.startswith("ip="):
                    return line[3:].strip()
                if line and "=" not in line:
                    return line
    return "192.168.50.178"


def boost_flash_page_size(target):
    """Boost small (e.g. 1 KB) internal Flash page_size up to 32 KB when RAM allows,
    and report whether on-chip CRC32 analyzer is supported."""
    has_analyzer = False
    for region in target.memory_map:
        if not region.is_flash:
            continue
        fl = getattr(region, "flash", None)
        if fl is None or not getattr(fl, "flash_algo", None):
            continue
        if getattr(fl, "use_analyzer", False):
            has_analyzer = True
        if not (0x08000000 <= region.start < 0x09000000):
            continue

        load_addr = fl.flash_algo.get("load_address", 0)
        end_algo = getattr(fl, "end_flash_algo", 0)
        end_stack = getattr(fl, "end_stack", 0) or fl.flash_algo.get("end_stack", 0)
        ram = target.memory_map.get_region_for_address(load_addr)
        if ram is None or not end_algo:
            continue

        sec_info = fl.get_sector_info(region.start)
        page_info = fl.get_page_info(region.start)
        blk = sec_info.size if sec_info else (region.blocksize or 0)
        old_ps = (page_info.size if page_info else 0) or fl.flash_algo.get("min_program_length", 1024)
        if blk < 16384 or old_ps <= 0 or old_ps >= 32768:
            continue

        # Check space above loaded algo in RAM vs space below load_addr (keeping 4 KB stack)
        code_end_aligned = (end_algo + 15) & ~0xF
        above_space = max(0, (ram.end + 1) - code_end_aligned)
        below_space = max(0, load_addr - (end_stack + 4096)) if end_stack else 0

        def best_ps(space_bytes):
            max_sz = min(32768, blk, space_bytes // 2)
            ps = old_ps
            while ps * 2 <= max_sz and (blk % (ps * 2) == 0):
                ps *= 2
            return ps

        ps_above = best_ps(above_space)
        ps_below = best_ps(below_space)
        if ps_above >= ps_below and ps_above > old_ps:
            new_ps = ps_above
            buf1 = code_end_aligned
            buf2 = buf1 + new_ps
            fl.page_buffers = [buf1, buf2]
            fl.flash_algo["page_buffers"] = [buf1, buf2]
            fl.double_buffer_supported = True
        elif ps_below > old_ps:
            new_ps = ps_below
            buf1 = (load_addr - new_ps) & ~0xF
            buf2 = (buf1 - new_ps) & ~0xF
            fl.page_buffers = [buf1, buf2]
            fl.flash_algo["page_buffers"] = [buf1, buf2]
            fl.begin_stack = buf2
            fl.flash_algo["begin_stack"] = buf2
            fl.double_buffer_supported = True
        else:
            continue

        subregions = list(region.submap) if getattr(region, "submap", None) else [region]
        for sub in subregions:
            sub._attributes["page_size"] = new_ps
        region._attributes["page_size"] = new_ps
        if getattr(region, "flm", None) is not None and hasattr(region.flm, "page_size"):
            region.flm.page_size = new_ps
        print(
            f"[C3-pyOCD] Wireless Turbo: {region.name} page_size {old_ps} B -> {new_ps} B "
            f"(2x double-buf @ 0x{fl.page_buffers[0]:08X}/0x{fl.page_buffers[1]:08X})",
            flush=True,
        )
    return has_analyzer


def open_session(args) -> Session:
    iface = ElaphureTCPInterface(args.ip, args.port_dap)
    dap = DAPAccessCMSISDAP(iface.serial_number, interface=iface)
    probe = CMSISDAPProbe(dap)
    options = {
        "frequency": args.freq,
        "connect_mode": args.connect,
        "cmsis_dap.limit_packets": False,
        "cache.enable_memory": True,
        "cache.enable_register": True,
        "cache.read_code_from_elf": True,
    }
    if getattr(args, "cmd", "") == "gdb":
        options["persist"] = True
        options["gdbserver_port"] = getattr(args, "port", 3333)
    if args.pack:
        options["pack"] = args.pack
    return Session(probe, target_override=args.target, options=options)


def main():
    parser = argparse.ArgumentParser(description="ESP32-C3 Wireless DAPLink pyOCD CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    def add_common(p):
        p.add_argument("--ip", default=load_default_ip(), help="ESP32-C3 IP (default: from config.txt)")
        p.add_argument("--port-dap", type=int, default=3240, help="elaphureLink TCP port (default: 3240)")
        p.add_argument("-t", "--target", default="cortex_m", help="Target name (e.g. stm32h743iitx, stm32f407vg)")
        p.add_argument("-f", "--freq", type=int, default=10000000, help="SWD clock Hz (default: 10000000)")
        p.add_argument("-M", "--connect", default="attach", choices=["attach", "halt", "pre-reset", "under-reset"],
                       help="Connect mode (default: attach)")
        p.add_argument("--pack", action="append", default=[], help="Path to Keil CMSIS-Pack (.pack) file")

    p_info = sub.add_parser("info", help="Connect and show target info")
    add_common(p_info)

    p_flash = sub.add_parser("flash", help="Flash a .hex / .elf / .bin file")
    add_common(p_flash)
    p_flash.add_argument("file", help="Path to .hex / .elf / .bin firmware file")
    p_flash.add_argument("--base-address", type=lambda x: int(x, 0), default=None, help="Base address for .bin")
    p_flash.add_argument("--chip-erase", action="store_true", help="Full chip erase (default: sector erase)")
    p_flash.add_argument("--no-reset", action="store_true", help="Do not reset target after flashing")

    p_gdb = sub.add_parser("gdb", help="Start GDB server for VS Code / arm-none-eabi-gdb")
    add_common(p_gdb)
    p_gdb.add_argument("--port", type=int, default=3333, help="GDB server TCP port (default: 3333)")
    p_gdb.add_argument("--elf", default="", help="Optional .elf/.axf path for instant local code-cache reads")

    p_read = sub.add_parser("read", help="Read target Flash and export as .bin or .hex")
    add_common(p_read)
    p_read.add_argument("out_file", help="Output .bin or .hex file path")
    p_read.add_argument("--addr", type=lambda x: int(x, 0), default=0x08000000, help="Start address (default: 0x08000000)")
    p_read.add_argument("--size", type=lambda x: int(x, 0), required=True, help="Length in bytes (e.g. 0x20000)")

    p_unlock = sub.add_parser("unlock", help="Unlock STM32H7 RDP Level 1 -> Level 0 (triggers full Mass Erase)")
    add_common(p_unlock)

    p_conv = sub.add_parser("convert", help="Convert between .bin and .hex")
    p_conv.add_argument("in_file", help="Input .bin or .hex file")
    p_conv.add_argument("out_file", help="Output .bin or .hex file")
    p_conv.add_argument("--base-address", type=lambda x: int(x, 0), default=0x08000000, help="Base address for .bin")

    p_lp = sub.add_parser("list-pack", help="List MCU target names inside a .pack file or unpacked DFP folder")
    p_lp.add_argument("pack_path", help="Path to .pack file or unpacked pack directory")

    p_sk = sub.add_parser("scan-keil", help="Scan installed DFP packs from a Keil MDK root directory")
    p_sk.add_argument("keil_dir", help="Keil MDK root directory (containing TOOLS.INI)")

    args = parser.parse_args()

    if args.cmd == "convert":
        from intelhex import IntelHex
        if not os.path.exists(args.in_file):
            print(f"[ERROR] Input file not found: {args.in_file}", file=sys.stderr)
            sys.exit(1)
        ih = IntelHex()
        if args.in_file.lower().endswith(".hex"):
            ih.loadhex(args.in_file)
        else:
            ih.loadbin(args.in_file, offset=args.base_address)
        if args.out_file.lower().endswith(".hex"):
            ih.write_hex_file(args.out_file)
        else:
            ih.tobinfile(args.out_file)
        print(f"[C3-pyOCD] Converted: {args.in_file} -> {args.out_file}", flush=True)
        return

    if args.cmd == "list-pack":
        from pyocd.target.pack import cmsis_pack
        from pyocd.target.pack.pack_target import ManagedPacks
        pack = cmsis_pack.CmsisPack(args.pack_path)
        seen = set()
        for dev in pack.devices:
            name = dev.part_number.lower()
            if name and name not in seen:
                seen.add(name)
                print(name)
        return

    if args.cmd == "scan-keil":
        pack_roots = []
        tools_ini = os.path.join(args.keil_dir, "TOOLS.INI")
        if os.path.exists(tools_ini):
            with open(tools_ini, "r", encoding="latin-1", errors="ignore") as f:
                for line in f:
                    if line.strip().upper().startswith("RTEPATH="):
                        val = line.split("=", 1)[1].strip().strip('"').strip("'")
                        if val and os.path.isdir(val):
                            pack_roots.append(val)
        default_arm_pack = os.path.join(args.keil_dir, "ARM", "PACK")
        if os.path.isdir(default_arm_pack) and default_arm_pack not in pack_roots:
            pack_roots.append(default_arm_pack)

        found = []
        for root in pack_roots:
            try:
                vendors = sorted(os.listdir(root))
            except OSError:
                continue
            for vendor in vendors:
                if vendor.startswith("."):
                    continue
                vdir = os.path.join(root, vendor)
                if not os.path.isdir(vdir):
                    continue
                try:
                    packs = sorted(os.listdir(vdir))
                except OSError:
                    continue
                for pname in packs:
                    pdir = os.path.join(vdir, pname)
                    if not os.path.isdir(pdir):
                        continue
                    try:
                        vers = sorted(
                            [d for d in os.listdir(pdir) if os.path.isdir(os.path.join(pdir, d))],
                            reverse=True
                        )
                    except OSError:
                        continue
                    for ver in vers:
                        ver_dir = os.path.join(pdir, ver)
                        pdscs = [fn for fn in os.listdir(ver_dir) if fn.lower().endswith(".pdsc")]
                        if not pdscs:
                            continue
                        pdsc_path = os.path.join(ver_dir, pdscs[0])
                        try:
                            with open(pdsc_path, "r", encoding="utf-8", errors="ignore") as pf:
                                head = pf.read(65536)
                            if "<devices>" not in head and "<device " not in head:
                                continue
                        except OSError:
                            continue
                        found.append((f"{vendor} / {pname} ({ver})", ver_dir))
                        break  # Keep newest version per pack
        for label, path in found:
            print(f"{label}|{path}")
        return

    print(f"[C3-pyOCD] Connecting to {args.ip}:{args.port_dap} (target={args.target}, SWD={args.freq} Hz)...")
    with open_session(args) as session:
        board = session.board
        target = board.target
        print(f"[C3-pyOCD] Connected! Target: {board.target_type} | DPIDR: 0x{target.dp.dpidr.idr:08X}")

        if args.cmd == "info":
            for i, core in target.cores.items():
                print(f"  Core {i}: {core.name} (state={core.get_state().name})")
            return

        if args.cmd == "unlock":
            FLASH_OPTKEYR   = 0x52002008
            FLASH_OPTCR     = 0x52002018
            FLASH_OPTSR_CUR = 0x5200201C
            FLASH_OPTSR_PRG = 0x52002020
            FLASH_OPTCCR    = 0x52002024

            if "stm32h7" not in args.target.lower() and args.target.lower() != "cortex_m":
                print(f"[ERROR] Wireless RDP unlock currently supports STM32H7 series (got target={args.target}).", flush=True)
                sys.exit(1)

            print("[C3-pyOCD] Resetting & halting target before RDP unlock...", flush=True)
            try:
                target.reset_and_halt()
            except Exception as e:
                print(f"[C3-pyOCD] Note: reset_and_halt skipped ({e}), halting core...", flush=True)
                target.halt()

            optsr = target.read32(FLASH_OPTSR_CUR)
            rdp = (optsr >> 8) & 0xFF
            print(f"[C3-pyOCD] Current FLASH_OPTSR_CUR = 0x{optsr:08X} (RDP = 0x{rdp:02X})", flush=True)

            if rdp == 0xAA:
                print("[C3-pyOCD] Chip is already UNLOCKED (RDP Level 0 = 0xAA). Nothing to do!", flush=True)
                print("ERASE_PROGRESS:100", flush=True)
                print("PROG_PROGRESS:100", flush=True)
                return
            if rdp == 0xCC:
                print("[ERROR] Chip is in RDP Level 2 (0xCC) — permanently locked in silicon, cannot be unlocked!", flush=True)
                sys.exit(2)

            # Clear any previous OPTCHANGEERR flag
            target.write32(FLASH_OPTCCR, 0x40000000)

            optcr = target.read32(FLASH_OPTCR)
            if optcr & 0x1:
                print("[C3-pyOCD] Unlocking FLASH_OPTCR via OPTKEYR...", flush=True)
                target.write32(FLASH_OPTKEYR, 0x08192A3B)
                target.write32(FLASH_OPTKEYR, 0x4C5D6E7F)
                optcr = target.read32(FLASH_OPTCR)
                if optcr & 0x1:
                    print(f"[ERROR] Failed to unlock FLASH_OPTCR (OPTCR=0x{optcr:08X})!", flush=True)
                    sys.exit(2)

            new_optsr = (optsr & 0xFFFF00FF) | 0x0000AA00
            print(f"[C3-pyOCD] Programming FLASH_OPTSR_PRG = 0x{new_optsr:08X} (RDP -> 0xAA, triggers Mass Erase)...", flush=True)
            target.write32(FLASH_OPTSR_PRG, new_optsr)
            target.write32(FLASH_OPTCR, (optcr & ~0x1) | 0x2)  # Set OPTSTART

            print("[C3-pyOCD] Waiting for STM32H7 Mass Erase & Option Byte reload (may take 10-30s)...", flush=True)
            t0 = time.time()
            done = False
            while time.time() - t0 < 60.0:
                elapsed = time.time() - t0
                pct = min(95, int(elapsed * 4.5))
                print(f"ERASE_PROGRESS:{pct}", flush=True)
                time.sleep(0.5)
                try:
                    cur = target.read32(FLASH_OPTSR_CUR)
                    if (cur & 0x1) == 0:
                        done = True
                        break
                except Exception:
                    # SWD bus may briefly stall during mass erase
                    pass

            if not done:
                print("[ERROR] Timed out waiting for OPT_BUSY to clear!", flush=True)
                sys.exit(2)

            cur = target.read32(FLASH_OPTSR_CUR)
            new_rdp = (cur >> 8) & 0xFF
            opt_err = (cur >> 30) & 0x1
            print(f"[C3-pyOCD] New FLASH_OPTSR_CUR = 0x{cur:08X} (RDP = 0x{new_rdp:02X}, OPTCHANGEERR = {opt_err})", flush=True)
            if opt_err or new_rdp != 0xAA:
                print("[ERROR] Option byte change did not complete cleanly! Try power-cycling the board and checking again.", flush=True)
                sys.exit(2)

            print("[C3-pyOCD] Resetting target...", flush=True)
            try:
                target.reset()
            except Exception:
                pass
            print("ERASE_PROGRESS:100", flush=True)
            print("PROG_PROGRESS:100", flush=True)
            print("[C3-pyOCD] RDP Level 1 UNLOCKED successfully! Chip is now blank (RDP Level 0 = 0xAA).", flush=True)
            return

        if args.cmd == "flash":
            if not os.path.exists(args.file):
                print(f"[ERROR] File not found: {args.file}", file=sys.stderr)
                sys.exit(1)
            print("[C3-pyOCD] Resetting & halting target before flash (clears MPU/Cache)...", flush=True)
            try:
                target.reset_and_halt()
            except Exception as e:
                print(f"[C3-pyOCD] Note: reset_and_halt skipped ({e}), halting core...", flush=True)
                target.halt()

            if "stm32h7" in args.target.lower():
                try:
                    optsr = target.read32(0x5200201C)
                    rdp = (optsr >> 8) & 0xFF
                    if rdp != 0xAA:
                        print(f"[ERROR] STM32H7 Read-Out Protection is ENABLED (OPTSR=0x{optsr:08X}, RDP=0x{rdp:02X} != 0xAA)!", flush=True)
                        print("[ERROR] Flash cannot be read or programmed while RDP Level 1 is active.", flush=True)
                        sys.exit(2)
                except Exception:
                    pass

            has_analyzer = boost_flash_page_size(target)
            if not has_analyzer:
                print("[C3-pyOCD] Pack has no on-chip CRC analyzer -> skipping slow Wi-Fi pre-read (direct sector erase).", flush=True)
            print(f"[C3-pyOCD] Flashing {args.file} ...", flush=True)
            state = {"phase": "ERASE", "last": -1}

            def on_progress(pct: float):
                val = int(max(0.0, min(1.0, pct)) * 100)
                if state["phase"] == "ERASE" and state["last"] > 0 and val < state["last"]:
                    print("ERASE_PROGRESS:100", flush=True)
                    state["phase"] = "PROG"
                    state["last"] = -1
                if val != state["last"]:
                    state["last"] = val
                    tag = "ERASE_PROGRESS" if state["phase"] == "ERASE" else "PROG_PROGRESS"
                    print(f"{tag}:{val}", flush=True)

            def do_program(use_smart: bool):
                state["phase"] = "ERASE"
                state["last"] = -1
                programmer = FileProgrammer(
                    session,
                    progress=on_progress,
                    chip_erase="chip" if args.chip_erase else "sector",
                    smart_flash=use_smart,
                    trust_crc=False,
                )
                programmer.program(args.file, base_address=args.base_address)

            try:
                do_program(has_analyzer)
            except Exception as e:
                if has_analyzer and ("TransferFaultError" in type(e).__name__ or "FAULT ACK" in str(e)):
                    print("[C3-pyOCD] Detected Flash read FAULT (e.g. STM32H7 ECC error on half-written sector).", flush=True)
                    print("[C3-pyOCD] Retrying with direct sector erase (smart_flash=False)...", flush=True)
                    do_program(False)
                else:
                    raise
            if not args.no_reset:
                print("[C3-pyOCD] Resetting target...", flush=True)
                target.reset()
            print("ERASE_PROGRESS:100", flush=True)
            print("PROG_PROGRESS:100", flush=True)
            print("[C3-pyOCD] Flash complete!", flush=True)
            return

        if args.cmd == "read":
            from intelhex import IntelHex
            addr = args.addr
            total = args.size
            if total <= 0:
                print("[ERROR] Size must be > 0", file=sys.stderr)
                sys.exit(1)
            print(f"[C3-pyOCD] Reading {total} bytes (0x{total:X}) from 0x{addr:08X} ...", flush=True)
            buf = bytearray()
            chunk_size = 4096
            last_pct = -1
            offset = 0
            while offset < total:
                n = min(chunk_size, total - offset)
                data = target.read_memory_block8(addr + offset, n)
                buf.extend(data)
                offset += n
                pct = int((offset * 100) / total)
                if pct != last_pct:
                    last_pct = pct
                    print(f"PROG_PROGRESS:{pct}", flush=True)
            out_dir = os.path.dirname(os.path.abspath(args.out_file))
            if out_dir and not os.path.exists(out_dir):
                os.makedirs(out_dir, exist_ok=True)
            if args.out_file.lower().endswith(".hex"):
                ih = IntelHex()
                ih.frombytes(buf, offset=addr)
                ih.write_hex_file(args.out_file)
            else:
                with open(args.out_file, "wb") as f:
                    f.write(buf)
            print("PROG_PROGRESS:100", flush=True)
            print(f"[C3-pyOCD] Read complete! Saved {len(buf)} bytes -> {args.out_file}", flush=True)
            return

        if args.cmd == "gdb":
            if getattr(args, "elf", "") and os.path.exists(args.elf):
                target.elf = args.elf
                print(f"[C3-pyOCD] Attached ELF code cache: {args.elf}", flush=True)
            print(f"[C3-pyOCD] Starting persistent GDB server on localhost:{args.port} (Ctrl+C to stop)...", flush=True)
            gdb = GDBServer(session, core=0)
            gdb.start()
            try:
                while gdb.is_alive():
                    gdb.join(0.5)
            except KeyboardInterrupt:
                gdb.stop()


if __name__ == "__main__":
    main()
