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
import http.client
import json
import os
import socket
import struct
import sys
import time
import zlib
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

        # Check space above all algo+stack in RAM vs space below load_addr (keeping 4 KB stack)
        highest_used = max(end_algo, getattr(fl, "begin_stack", 0) or 0, end_stack or 0)
        code_end_aligned = (highest_used + 15) & ~0xF
        above_space = max(0, (ram.end + 1) - code_end_aligned)
        below_space = max(0, load_addr - (end_stack + 4096)) if (end_stack and end_stack < load_addr) else 0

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


def load_firmware_segments(file_path: str, base_address=None):
    """Parse .hex / .bin / .elf / .axf into sorted, merged [(start_addr, bytes), ...]."""
    ext = os.path.splitext(file_path)[1].lower()
    segs = []
    if ext == ".hex":
        from intelhex import IntelHex
        ih = IntelHex()
        ih.loadhex(file_path)
        for s, e in ih.segments():
            if e > s:
                segs.append((s, bytes(ih.tobinarray(start=s, end=e - 1))))
    elif ext == ".bin":
        with open(file_path, "rb") as f:
            data = f.read()
        addr = base_address if base_address is not None else 0x08000000
        if data:
            segs.append((addr, data))
    else:
        from elftools.elf.elffile import ELFFile
        with open(file_path, "rb") as f:
            elf = ELFFile(f)
            for seg in elf.iter_segments():
                if seg["p_type"] == "PT_LOAD" and seg["p_filesz"] > 0:
                    segs.append((int(seg["p_paddr"]), seg.data()))

    segs.sort(key=lambda x: x[0])
    merged = []
    for addr, data in segs:
        if merged and merged[-1][0] + len(merged[-1][1]) == addr:
            merged[-1] = (merged[-1][0], merged[-1][1] + data)
        else:
            merged.append((addr, data))
    return merged


class Vendor0x88Client:
    """ESP32-C3 elaphureLink 0x88 FlashOS high-speed streaming protocol client."""

    EL_CAPABILITY = 0x00
    EL_VENDOR_SCOPE_ENTER = 0x02
    EL_VENDOR_SCOPE_EXIT = 0x03
    EL_FLASHOS_LOAD_ALGORITHM = 0x04
    EL_FLASHOS_EXECUTE_FUNCTION = 0x05
    EL_FLASHOS_ERASE_SECTOR = 0x06
    EL_FLASHOS_PROGRAM_PAGE = 0x07
    EL_OUTSTANDING_CONFIGURE = 0x08

    def __init__(self, iface: ElaphureTCPInterface):
        self._iface = iface

    def send(self, cmd_type: int, payload: bytes = b""):
        hdr = bytes([0x88, cmd_type, (len(payload) >> 8) & 0xFF, len(payload) & 0xFF])
        self._iface._sock.sendall(hdr + payload)

    def recv(self):
        hdr = self._iface._recv_exact(4)
        if hdr[0] != 0x88:
            raise RuntimeError(f"Unexpected 0x88 response prefix: {hdr.hex()}")
        status = hdr[1]
        rlen = (hdr[2] << 8) | hdr[3]
        body = self._iface._recv_exact(rlen) if rlen else b""
        return status, body

    def call(self, cmd_type: int, payload: bytes = b""):
        self.send(cmd_type, payload)
        status, body = self.recv()
        if status != 0:
            raise RuntimeError(f"ESP32-C3 0x88 cmd 0x{cmd_type:02X} failed (status={status})")
        return body

    def is_supported(self) -> bool:
        try:
            body = self.call(self.EL_CAPABILITY, b"\x00")
            # Expect [0x00, 0xFF, 0x80] (all cmds 0..8 supported)
            return len(body) >= 3 and body[1] == 0xFF
        except Exception:
            return False


def flash_via_vendor_0x88(session, target, file_path: str, base_address=None, chip_erase: bool = False) -> bool:
    """Use ESP32-C3 0x88 FlashOS streaming (same engine as Keil ~100 KB/s).
    Returns True if completed via 0x88, False to fall back to standard pyOCD."""
    dap_link = session.probe._link
    iface = dap_link._interface
    if not isinstance(iface, ElaphureTCPInterface):
        return False

    segments = load_firmware_segments(file_path, base_address)
    if not segments:
        return False

    # Map firmware segments to Flash regions (splitting across bank boundaries like STM32H7 Bank1/Bank2)
    region_jobs = []  # [(region, [(addr, bytes), ...])]
    region_map = {}
    for seg_addr, seg_data in segments:
        pos = 0
        while pos < len(seg_data):
            cur_addr = seg_addr + pos
            region = target.memory_map.get_region_for_address(cur_addr)
            if region is None or not region.is_flash:
                return False
            fl = getattr(region, "flash", None)
            if fl is None or not getattr(fl, "flash_algo", None):
                return False
            algo = fl.flash_algo
            if (algo.get("pc_erase_sector", 0xFFFFFFFF) == 0xFFFFFFFF or
                    algo.get("pc_program_page", 0xFFFFFFFF) == 0xFFFFFFFF or
                    not fl.page_buffers):
                return False
            take = min(len(seg_data) - pos, (region.end + 1) - cur_addr)
            if region not in region_map:
                region_map[region] = []
                region_jobs.append((region, region_map[region]))
            region_map[region].append((cur_addr, seg_data[pos:pos + take]))
            pos += take

    # Flush any queued CMSIS-DAP packets before taking over TCP socket for 0x88
    dap_link.flush()
    vc = Vendor0x88Client(iface)
    if not vc.is_supported():
        return False

    # Pre-calculate total sectors & total bytes for smooth progress bars
    all_region_sectors = []
    total_sectors = 0
    total_bytes = 0
    for region, chunks in region_jobs:
        fl = region.flash
        seen_secs = {}
        for c_addr, c_data in chunks:
            total_bytes += len(c_data)
            a = c_addr
            end = c_addr + len(c_data)
            while a < end:
                si = fl.get_sector_info(a)
                if si is None:
                    return False
                seen_secs[si.base_addr] = si.size
                a = si.base_addr + si.size
        secs = sorted(seen_secs.items())
        all_region_sectors.append(secs)
        total_sectors += len(secs)

    print(
        f"[C3-pyOCD] ESP32-C3 0x88 FlashOS Turbo ENABLED! "
        f"({total_bytes / 1024.0:.1f} KB, {total_sectors} sector(s), 4x TCP pipeline)",
        flush=True,
    )
    t_start = time.time()
    erased_count = 0
    programmed_bytes = 0
    last_erase_pct = -1
    last_prog_pct = -1

    def setup_region_algo(region):
        fl = region.flash
        algo = fl.flash_algo
        ins = algo["instructions"]
        algo_bytes = struct.pack(f"<{len(ins)}I", *ins)
        load_addr = algo["load_address"]
        break_ptr = load_addr + 1
        sp = fl.begin_stack
        sb = fl.static_base
        pc_init = algo["pc_init"] & ~1
        pc_uninit = algo["pc_unInit"] & ~1
        pc_erase_sec = algo["pc_erase_sector"] & ~1
        pc_erase_all = algo.get("pc_eraseAll", 0xFFFFFFFF)
        pc_prog_page = algo["pc_program_page"] & ~1
        ram_buf = fl.page_buffers[0]
        min_prog = max(32, algo.get("min_program_length", 1024))
        page_sz = max(min_prog, fl.get_page_info(region.start).size)

        resp_win = vc.call(vc.EL_OUTSTANDING_CONFIGURE, struct.pack("<H", 4))
        window = struct.unpack_from("<H", resp_win, 1)[0] if len(resp_win) >= 3 else 4
        window = max(1, min(window, 4))

        desc = struct.pack(
            "<IIIIIIIBBBB",
            break_ptr, sp, sb, pc_prog_page, 0, pc_erase_sec, ram_buf, 0xFF, 0, 0, 0
        )
        off = 0
        first = True
        while off < len(algo_bytes) or first:
            max_chunk = 1280 if not first else 1240
            part = algo_bytes[off:off + max_chunk]
            is_last = (off + len(part)) >= len(algo_bytes)
            flags = (0x80 if first else 0) | (0x40 if is_last else 0)
            payload = struct.pack("<II", flags, load_addr + off) + (desc if first else b"") + part
            vc.call(vc.EL_FLASHOS_LOAD_ALGORITHM, payload)
            off += len(part)
            first = False

        def exec_fn(pc, r0=0, r1=0, r2=0, r3=0):
            if pc == 0xFFFFFFFF or pc == 0xFFFFFFFE:
                return
            vc.call(
                vc.EL_FLASHOS_EXECUTE_FUNCTION,
                struct.pack("<IIIIIIII", r0, r1, r2, r3, pc & ~1, sb, sp, break_ptr),
            )

        return window, min_prog, page_sz, pc_init, pc_uninit, pc_erase_all, exec_fn

    # Phase 1: Erase ALL touched regions first (ERASE_PROGRESS 0% -> 100%)
    for (region, _chunks), secs in zip(region_jobs, all_region_sectors):
        vc.call(vc.EL_VENDOR_SCOPE_ENTER)
        try:
            _, _, _, pc_init, pc_uninit, pc_erase_all, exec_fn = setup_region_algo(region)
            exec_fn(pc_init, region.start, 0, 1, 0)
            if chip_erase and pc_erase_all != 0xFFFFFFFF:
                exec_fn(pc_erase_all)
                erased_count += len(secs)
                print("ERASE_PROGRESS:100", flush=True)
            else:
                for sec_addr, sec_size in secs:
                    vc.call(vc.EL_FLASHOS_ERASE_SECTOR, struct.pack("<II", sec_addr, sec_size))
                    erased_count += 1
                    pct = int((erased_count * 100) / max(1, total_sectors))
                    if pct != last_erase_pct:
                        last_erase_pct = pct
                        print(f"ERASE_PROGRESS:{pct}", flush=True)
            exec_fn(pc_uninit, 1, 0, 0, 0)
        finally:
            try:
                vc.call(vc.EL_VENDOR_SCOPE_EXIT)
            except Exception:
                pass
    print("ERASE_PROGRESS:100", flush=True)

    # Phase 2: Program ALL regions with merged page map (PROG_PROGRESS 0% -> 100%)
    for region, chunks in region_jobs:
        vc.call(vc.EL_VENDOR_SCOPE_ENTER)
        try:
            window, min_prog, page_sz, pc_init, pc_uninit, _, exec_fn = setup_region_algo(region)
            t_prog0 = time.time()
            exec_fn(pc_init, region.start, 0, 2, 0)

            # Merge all chunks by page_sz boundary first so non-contiguous segments
            # sharing the same page never overwrite each other with 0xFF padding.
            page_map = {}  # page_base -> [bytearray(page_sz), max_used_offset, real_bytes]
            for c_addr, c_data in chunks:
                p_off = 0
                while p_off < len(c_data):
                    addr = c_addr + p_off
                    p_base = (addr // page_sz) * page_sz
                    in_page = addr - p_base
                    take = min(len(c_data) - p_off, page_sz - in_page)
                    entry = page_map.get(p_base)
                    if entry is None:
                        entry = [bytearray(b"\xFF") * page_sz, 0, 0]
                        page_map[p_base] = entry
                    entry[0][in_page:in_page + take] = c_data[p_off:p_off + take]
                    if in_page + take > entry[1]:
                        entry[1] = in_page + take
                    entry[2] += take
                    p_off += take

            pages = []
            for p_base in sorted(page_map.keys()):
                buf, max_end, real_len = page_map[p_base]
                aligned_len = ((max_end + min_prog - 1) // min_prog) * min_prog
                aligned_len = min(page_sz, max(min_prog, aligned_len))
                pages.append((p_base, bytes(buf[:aligned_len]), real_len))

            in_flight = 0
            pending_bytes_q = deque()

            def drain_one():
                nonlocal in_flight, programmed_bytes, last_prog_pct
                st, _ = vc.recv()
                in_flight -= 1
                done_b = pending_bytes_q.popleft()
                if st != 0:
                    raise RuntimeError("ESP32-C3 0x88 ProgramPage failed!")
                if done_b:
                    programmed_bytes += done_b
                    pct = min(100, int((programmed_bytes * 100) / max(1, total_bytes)))
                    if pct != last_prog_pct:
                        last_prog_pct = pct
                        print(f"PROG_PROGRESS:{pct}", flush=True)

            CHUNK_MAX = 1360
            for p_addr, p_bytes, real_len in pages:
                pos = 0
                plen = len(p_bytes)
                while pos < plen:
                    if in_flight >= window:
                        drain_one()
                    part = p_bytes[pos:pos + CHUNK_MAX]
                    is_last = (pos + len(part)) >= plen
                    if is_last:
                        payload = b"\x80" + struct.pack("<II", p_addr, plen) + part
                        vc.send(vc.EL_FLASHOS_PROGRAM_PAGE, payload)
                        pending_bytes_q.append(real_len)
                    else:
                        payload = b"\x00" + part
                        vc.send(vc.EL_FLASHOS_PROGRAM_PAGE, payload)
                        pending_bytes_q.append(0)
                    in_flight += 1
                    pos += len(part)

            while in_flight > 0:
                drain_one()

            exec_fn(pc_uninit, 2, 0, 0, 0)
            prog_dt = max(0.01, time.time() - t_prog0)
            print(
                f"[C3-pyOCD] {region.name} programmed via 0x88 in {prog_dt:.2f}s "
                f"({(sum(len(d) for _, d in chunks) / 1024.0) / prog_dt:.1f} KB/s)",
                flush=True,
            )
        finally:
            try:
                while in_flight > 0:
                    vc.recv()
                    in_flight -= 1
            except Exception:
                pass
            try:
                vc.call(vc.EL_VENDOR_SCOPE_EXIT)
            except Exception:
                pass

    # Reset pyOCD's cached DP_SELECT / AP_CSW since C3 0x88 modified them directly over SWD
    if hasattr(target.dp, "_select"):
        target.dp._select = -1
    if hasattr(target.dp, "aps"):
        for ap in target.dp.aps.values():
            if hasattr(ap, "_csw"):
                ap._csw = -1

    total_dt = time.time() - t_start
    print(f"[C3-pyOCD] 0x88 FlashOS total time: {total_dt:.2f}s", flush=True)
    return True


def open_session(args, connect_override=None) -> Session:
    cmd = getattr(args, "cmd", "")
    is_rdp_op = cmd in ("unlock", "lock")
    is_usb = bool(getattr(args, "usb", False))
    tgt_l = (args.target or "").lower()
    disable_dbg_seq = any(k in tgt_l for k in ("stm32f1", "gd32f1", "apm32f1"))
    options = {
        "frequency": min(args.freq, 1000000) if is_rdp_op else args.freq,
        "connect_mode": connect_override or args.connect,
        "cmsis_dap.limit_packets": is_usb,
        "pack.debug_sequences.enable": not disable_dbg_seq,
        "cache.enable_memory": True,
        "cache.enable_register": True,
        "cache.read_code_from_elf": True,
    }
    if cmd == "gdb":
        options["persist"] = True
        options["gdbserver_port"] = getattr(args, "port", 3333)
    if args.pack and not is_rdp_op:
        options["pack"] = args.pack
    tgt_override = "cortex_m" if is_rdp_op else args.target

    if getattr(args, "usb", False):
        from pyocd.core.helpers import ConnectHelper
        probes = ConnectHelper.get_all_connected_probes(blocking=False)
        if not probes:
            raise RuntimeError("No USB CMSIS-DAP probe found! Ensure ESP32-S3 is plugged into USB.")
        uid_filter = (getattr(args, "uid", "") or "").strip().upper()
        chosen = None
        if uid_filter:
            for p in probes:
                if uid_filter in (getattr(p, "unique_id", "") or "").upper():
                    chosen = p
                    break
        if chosen is None:
            for p in probes:
                desc = (getattr(p, "description", "") or "").upper()
                if "ESP32-S3" in desc or "CMSIS-DAP" in desc:
                    chosen = p
                    break
        if chosen is None:
            chosen = probes[0]
        return Session(chosen, target_override=tgt_override, options=options)

    iface = ElaphureTCPInterface(args.ip, args.port_dap)
    dap = DAPAccessCMSISDAP(iface.serial_number, interface=iface)
    probe = CMSISDAPProbe(dap)
    return Session(probe, target_override=tgt_override, options=options)


class AutoConnectSession:
    """Context manager that opens pyOCD session with automatic under-reset fallback
    when attach fails (e.g. target firmware disabled SWD pins or entered Sleep/STOP)."""

    def __init__(self, args):
        self._args = args
        self._sess = None

    def __enter__(self):
        try:
            self._sess = open_session(self._args)
            self._sess.open()
            return self._sess
        except Exception as e:
            if self._sess is not None:
                try:
                    self._sess.close()
                except Exception:
                    pass
                self._sess = None
            if self._args.connect != "under-reset" and self._args.cmd in ("info", "flash", "unlock", "lock", "erase", "read"):
                print(f"[C3-pyOCD] Attach failed ({e}), retrying with hardware under-reset...", flush=True)
                self._sess = open_session(self._args, connect_override="under-reset")
                self._sess.open()
                return self._sess
            raise

    def __exit__(self, exc_type, exc_val, exc_tb):
        if self._sess is not None:
            self._sess.close()
            self._sess = None
        return False


def main():
    parser = argparse.ArgumentParser(description="ESP32-C3 Wireless DAPLink pyOCD CLI")
    sub = parser.add_subparsers(dest="cmd", required=True)

    def add_common(p):
        p.add_argument("--ip", default=load_default_ip(), help="ESP32-C3/S3 IP (default: from config.txt)")
        p.add_argument("--usb", action="store_true", help="Connect directly to ESP32-S3 native USB CMSIS-DAP v2")
        p.add_argument("--uid", default="", help="Optional USB serial number when multiple S3 probes are attached")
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

    p_unlock = sub.add_parser("unlock", help="Unlock RDP Level 1 -> Level 0 (STM32H7/F4/F7/F1/F0/F3/G4/L4/G0, Mass Erase)")
    add_common(p_unlock)

    p_lock = sub.add_parser("lock", help="Enable RDP Level 1 read-out protection (STM32H7/F4/F7/F1/F0/F3/G4/L4/G0)")
    add_common(p_lock)

    p_erase = sub.add_parser("erase", help="Full chip erase (erases all Flash banks)")
    add_common(p_erase)

    p_conv = sub.add_parser("convert", help="Convert between .bin and .hex")
    p_conv.add_argument("in_file", help="Input .bin or .hex file")
    p_conv.add_argument("out_file", help="Output .bin or .hex file")
    p_conv.add_argument("--base-address", type=lambda x: int(x, 0), default=0x08000000, help="Base address for .bin")

    p_lp = sub.add_parser("list-pack", help="List MCU target names inside a .pack file or unpacked DFP folder")
    p_lp.add_argument("pack_path", help="Path to .pack file or unpacked pack directory")

    p_sk = sub.add_parser("scan-keil", help="Scan installed DFP packs from a Keil MDK root directory")
    p_sk.add_argument("keil_dir", help="Keil MDK root directory (containing TOOLS.INI)")

    p_uo = sub.add_parser("upload-offline", help="Pack FlashOS algo + firmware and upload to ESP32-C3 offline Flash")
    add_common(p_uo)
    p_uo.add_argument("file", help="Path to .hex / .elf / .axf / .bin firmware file")
    p_uo.add_argument("--base-address", type=lambda x: int(x, 0), default=None, help="Base address for .bin")
    p_uo.add_argument("--chip-erase", action="store_true", help="Use full chip erase when flashing offline")
    p_uo.add_argument("--no-reset", action="store_true", help="Do not reset target after offline flashing")
    p_uo.add_argument("--lock-rdp", action="store_true", help="Enable RDP Level 1 read-out protection after offline flashing")

    p_pg = sub.add_parser("pins-get", help="Read live GPIO pin mapping over native USB CMSIS-DAP (ESP32-S3)")
    p_pg.add_argument("--uid", default="", help="Optional USB serial number")

    p_ps = sub.add_parser("pins-set", help="Save GPIO pin mapping & reboot ESP32-S3 over native USB CMSIS-DAP")
    p_ps.add_argument("--uid", default="", help="Optional USB serial number")
    p_ps.add_argument("--pins", required=True, help="Comma-separated 9 GPIOs: u1tx,u1rx,nrst,clk,dio,u2tx,u2rx,u3tx,u3rx")

    p_oi = sub.add_parser("offline-info", help="Query ESP32-S3 offline storage info over USB")
    p_oi.add_argument("--uid", default="", help="Optional USB serial number")

    p_of = sub.add_parser("offline-flash", help="Trigger ESP32-S3 standalone offline flash over USB")
    p_of.add_argument("--uid", default="", help="Optional USB serial number")

    p_oe = sub.add_parser("offline-erase", help="Clear ESP32-S3 offline storage over USB")
    p_oe.add_argument("--uid", default="", help="Optional USB serial number")

    p_rst = sub.add_parser("reset", help="Pulse target hardware nRESET (50ms) over native USB CMSIS-DAP")
    p_rst.add_argument("--uid", default="", help="Optional USB serial number")

    p_wg = sub.add_parser("wifi-get", help="Read current Wi-Fi SSID & status from ESP32-S3 over USB")
    p_wg.add_argument("--uid", default="", help="Optional USB serial number")

    p_ws = sub.add_parser("wifi-set", help="Configure Wi-Fi SSID & password on ESP32-S3 over USB and reboot")
    p_ws.add_argument("--uid", default="", help="Optional USB serial number")
    p_ws.add_argument("--ssid", required=True, help="2.4GHz Wi-Fi SSID")
    p_ws.add_argument("--password", default="", help="Wi-Fi password (empty for open network)")

    p_wsc = sub.add_parser("wifi-scan", help="Trigger ESP32-S3 to scan nearby 2.4GHz Wi-Fi networks over USB")
    p_wsc.add_argument("--uid", default="", help="Optional USB serial number")

    args = parser.parse_args()

    def open_usb_vendor_iface(uid_str):
        from pyocd.core.helpers import ConnectHelper
        probes = ConnectHelper.get_all_connected_probes(blocking=False)
        if not probes:
            return None
        uid_f = (uid_str or "").strip().upper()
        chosen = None
        if uid_f:
            for p in probes:
                if uid_f in (getattr(p, "unique_id", "") or "").upper():
                    chosen = p
                    break
        if chosen is None:
            for p in probes:
                if "ESP32-S3" in (getattr(p, "description", "") or "").upper():
                    chosen = p
                    break
        if chosen is None:
            chosen = probes[0]
        iface = chosen._link._interface
        iface.open()
        return iface

    if args.cmd in ("pins-get", "pins-set", "offline-info", "offline-flash", "offline-erase", "reset", "wifi-get", "wifi-set", "wifi-scan"):
        iface = open_usb_vendor_iface(getattr(args, "uid", ""))
        if iface is None:
            print('{"ok":false,"err":"No USB CMSIS-DAP probe found"}', flush=True)
            sys.exit(1)
        try:
            if args.cmd == "pins-get":
                iface.write([0x8A])
                resp = iface.read()
                if not resp or len(resp) < 13 or resp[0] != 0x8A or resp[1] != 0x00:
                    print('{"ok":false,"err":"USB device rejected 0x8A (please flash latest S3 v2.0 firmware)"}', flush=True)
                    sys.exit(2)
                print(
                    f'{{"ok":true,"chip":"esp32s3","u1tx":{resp[4]},"u1rx":{resp[5]},'
                    f'"nrst":{resp[6]},"clk":{resp[7]},"dio":{resp[8]},'
                    f'"u2tx":{resp[9]},"u2rx":{resp[10]},"u3tx":{resp[11]},"u3rx":{resp[12]}}}',
                    flush=True,
                )
            elif args.cmd == "pins-set":
                parts = [int(x.strip()) for x in args.pins.split(",")]
                if len(parts) < 9:
                    print('{"ok":false,"err":"Expected 9 GPIO numbers"}', flush=True)
                    sys.exit(1)
                iface.write([0x8B, 9] + parts[:9])
                resp = iface.read()
                if not resp or len(resp) < 2 or resp[0] != 0x8B or resp[1] != 0x00:
                    print('{"ok":false,"err":"Device rejected pin config (invalid or duplicate GPIO)"}', flush=True)
                    sys.exit(2)
                print('{"ok":true}', flush=True)
            elif args.cmd == "offline-info":
                buf = bytearray()
                off = 0
                total_len = None
                while True:
                    iface.write([0x8C, off & 0xFF, (off >> 8) & 0xFF])
                    resp = iface.read()
                    if not resp or len(resp) < 4 or resp[0] != 0x8C or resp[1] != 0x00:
                        print('{"ok":false,"err":"USB device rejected 0x8C (please update S3 firmware)"}', flush=True)
                        sys.exit(2)
                    total_len = resp[2] | (resp[3] << 8)
                    chunk = bytes(resp[4:])
                    if not chunk:
                        break
                    buf.extend(chunk)
                    off += len(chunk)
                    if off >= total_len:
                        break
                print(buf[:total_len].decode("utf-8", errors="ignore"), flush=True)
            elif args.cmd == "offline-flash":
                iface.write([0x8F])
                resp = iface.read()
                ok = bool(resp and len(resp) >= 2 and resp[0] == 0x8F and resp[1] == 0x00)
                print('{"ok":true}' if ok else '{"ok":false}', flush=True)
                if not ok:
                    sys.exit(2)
            elif args.cmd == "offline-erase":
                iface.write([0x90])
                resp = iface.read()
                ok = bool(resp and len(resp) >= 2 and resp[0] == 0x90 and resp[1] == 0x00)
                print('{"ok":true}' if ok else '{"ok":false}', flush=True)
                if not ok:
                    sys.exit(2)
            elif args.cmd == "reset":
                # Standard CMSIS-DAP DAP_SWJ_Pins (0x10): bit7 = nRESET
                iface.write([0x10, 0x00, 0x80, 0, 0, 0, 0])
                iface.read()
                time.sleep(0.05)
                iface.write([0x10, 0x80, 0x80, 0, 0, 0, 0])
                iface.read()
                print('{"ok":true}', flush=True)
            elif args.cmd == "wifi-get":
                iface.write([0x91])
                resp = iface.read()
                if not resp or len(resp) < 4 or resp[0] != 0x91 or resp[1] != 0x00:
                    print('{"ok":false,"err":"USB 0x91 rejected (update S3 firmware)"}', flush=True)
                    sys.exit(2)
                conn = (resp[2] != 0)
                slen = resp[3]
                ssid = bytes(resp[4:4 + slen]).decode("utf-8", errors="ignore")
                esc_ssid = ssid.replace("\\", "\\\\").replace('"', '\\"')
                print(f'{{"ok":true,"connected":{"true" if conn else "false"},"ssid":"{esc_ssid}"}}', flush=True)
            elif args.cmd == "wifi-set":
                s_bytes = args.ssid.encode("utf-8")[:32]
                p_bytes = (args.password or "").encode("utf-8")[:61]
                if not s_bytes:
                    print('{"ok":false,"err":"SSID cannot be empty"}', flush=True)
                    sys.exit(1)
                iface.write([0x92, len(s_bytes)] + list(s_bytes))
                r1 = iface.read()
                if not r1 or len(r1) < 2 or r1[0] != 0x92 or r1[1] != 0x00:
                    print('{"ok":false,"err":"USB 0x92 rejected (update S3 firmware)"}', flush=True)
                    sys.exit(2)
                iface.write([0x93, len(p_bytes)] + list(p_bytes))
                r2 = iface.read()
                if not r2 or len(r2) < 2 or r2[0] != 0x93 or r2[1] != 0x00:
                    print('{"ok":false,"err":"USB 0x93 rejected (save failed)"}', flush=True)
                    sys.exit(2)
                print('{"ok":true}', flush=True)
            elif args.cmd == "wifi-scan":
                iface.write([0x94, 0])
                resp = iface.read()
                if not resp or len(resp) < 7 or resp[0] != 0x94 or resp[1] != 0x00:
                    print("ERR:USB 0x94 rejected (please flash latest S3 firmware)", flush=True)
                    sys.exit(2)
                total = resp[2]
                for idx in range(total):
                    if idx > 0:
                        iface.write([0x94, idx])
                        resp = iface.read()
                        if not resp or len(resp) < 7 or resp[0] != 0x94 or resp[1] != 0x00:
                            break
                    rssi = resp[4] if resp[4] < 128 else (resp[4] - 256)
                    enc = resp[5]
                    slen = resp[6]
                    ssid = bytes(resp[7:7 + slen]).decode("utf-8", errors="ignore").replace("|", " ")
                    print(f"AP|{ssid}|{rssi}|{enc}", flush=True)
        finally:
            try:
                iface.close()
            except Exception:
                pass
        return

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

    if args.cmd == "upload-offline":
        if not os.path.exists(args.file):
            print(f"[ERROR] File not found: {args.file}", file=sys.stderr)
            sys.exit(1)

        # Build offline bundle WITHOUT requiring a target MCU to be physically connected!
        segments = load_firmware_segments(args.file, args.base_address)
        if not segments:
            print("[ERROR] Firmware file contains no loadable data.", file=sys.stderr)
            sys.exit(1)

        target_name = args.target.lower()
        mem_map = None
        if args.pack:
            from pyocd.target.pack.cmsis_pack import CmsisPack
            for pk in args.pack:
                p = CmsisPack(pk)
                for dev in p.devices:
                    if dev.part_number.lower() == target_name:
                        mem_map = dev.memory_map
                        break
                if mem_map is not None:
                    break
        if mem_map is None:
            from pyocd.target import TARGET
            t_cls = TARGET.get(target_name)
            if t_cls is None:
                print(f"[ERROR] Unknown target '{args.target}'. Select a Keil Pack or valid built-in target.", file=sys.stderr)
                sys.exit(1)
            mem_map = getattr(t_cls, "MEMORY_MAP", None)
        if mem_map is None:
            print(f"[ERROR] Could not resolve memory map for target '{args.target}'.", file=sys.stderr)
            sys.exit(1)

        # Map segments to Flash regions & extract FlashOS algorithm + sectors + merged pages
        region_chunks = []
        region_idx_map = {}
        for seg_addr, seg_data in segments:
            pos = 0
            while pos < len(seg_data):
                cur_addr = seg_addr + pos
                reg = mem_map.get_region_for_address(cur_addr)
                if reg is None or not reg.is_flash:
                    print(f"[ERROR] Address 0x{cur_addr:08X} is not in any Flash region of {args.target}.", file=sys.stderr)
                    sys.exit(1)
                take = min(len(seg_data) - pos, (reg.end + 1) - cur_addr)
                if reg not in region_idx_map:
                    region_idx_map[reg] = len(region_chunks)
                    region_chunks.append((reg, []))
                region_chunks[region_idx_map[reg]][1].append((cur_addr, seg_data[pos:pos + take]))
                pos += take

        if len(region_chunks) > 4:
            print(f"[ERROR] Too many Flash regions ({len(region_chunks)} > 4).", file=sys.stderr)
            sys.exit(1)

        from pyocd.core.memory_map import MemoryType
        default_ram = mem_map.get_default_region_of_type(MemoryType.RAM)
        if default_ram is None:
            print("[ERROR] Target has no RAM region for FlashOS algorithm.", file=sys.stderr)
            sys.exit(1)

        packed_regions = []
        total_fw_bytes = 0
        for reg, chunks in region_chunks:
            if getattr(reg, "flm", None) is not None and hasattr(reg.flm, "get_pyocd_flash_algo"):
                flm = reg.flm
                sec_sz_default = flm.sector_sizes[0][1] if flm.sector_sizes else 0x20000
                ram_start = reg._attributes.get("_RAMstart", default_ram.start)
                ram_reg = mem_map.get_region_for_address(ram_start) or default_ram
                algo = flm.get_pyocd_flash_algo(flm.page_size, ram_reg)
                sec_sizes = flm.sector_sizes
                old_ps = flm.page_size
            elif isinstance(getattr(reg, "flm", None), dict) or isinstance(getattr(reg, "_algo", None), dict):
                algo = dict(reg.flm if isinstance(getattr(reg, "flm", None), dict) else reg._algo)
                sec_sz_default = reg.blocksize or 0x20000
                sec_sizes = algo.get("sector_sizes") or [(0, sec_sz_default)]
                old_ps = reg.page_size or algo.get("page_size") or algo.get("min_program_length", 1024)
                ram_reg = mem_map.get_region_for_address(algo["load_address"]) or default_ram
            else:
                print(f"[ERROR] Region {reg.name} has no FlashOS algorithm.", file=sys.stderr)
                sys.exit(1)

            ins = algo["instructions"]
            algo_bytes = struct.pack(f"<{len(ins)}I", *ins)
            load_addr = algo["load_address"]
            end_algo = load_addr + len(algo_bytes)
            end_stack = algo.get("end_stack", ram_reg.start)
            sp = algo["begin_stack"]
            sb = algo["static_base"]
            break_ptr = load_addr + 1
            min_prog = max(32, algo.get("min_program_length", old_ps or 1024))
            ram_buf = algo["page_buffers"][0]
            page_sz = old_ps or min_prog

            # Boost page_sz up to 32 KB when RAM allows (never overlap code OR stack!)
            if 0x08000000 <= reg.start < 0x09000000 and sec_sz_default >= 16384:
                highest_used = max(end_algo, sp, end_stack)
                code_end_aligned = (highest_used + 15) & ~0xF
                above = max(0, (ram_reg.end + 1) - code_end_aligned)
                below = max(0, load_addr - (end_stack + 4096)) if end_stack < load_addr else 0
                if above >= 32768:
                    page_sz = min(32768, sec_sz_default)
                    ram_buf = code_end_aligned
                elif below >= 16384:
                    page_sz = min(16384, sec_sz_default)
                    ram_buf = (load_addr - page_sz) & ~0xF
                    sp = ram_buf

            # Helper to resolve sector (base, size) for an address in this region
            def get_sec(addr):
                off_in_reg = addr - reg.start
                s_sz = sec_sz_default
                for s_off, sz in sec_sizes:
                    if off_in_reg >= s_off:
                        s_sz = sz
                base = reg.start + ((off_in_reg // s_sz) * s_sz)
                return base, s_sz

            seen_secs = {}
            page_map = {}
            for c_addr, c_data in chunks:
                total_fw_bytes += len(c_data)
                a = c_addr
                end = c_addr + len(c_data)
                while a < end:
                    sb_addr, s_sz = get_sec(a)
                    seen_secs[sb_addr] = s_sz
                    a = sb_addr + s_sz
                p_off = 0
                while p_off < len(c_data):
                    addr = c_addr + p_off
                    p_base = (addr // page_sz) * page_sz
                    in_page = addr - p_base
                    take = min(len(c_data) - p_off, page_sz - in_page)
                    entry = page_map.get(p_base)
                    if entry is None:
                        entry = [bytearray(b"\xFF") * page_sz, 0]
                        page_map[p_base] = entry
                    entry[0][in_page:in_page + take] = c_data[p_off:p_off + take]
                    if in_page + take > entry[1]:
                        entry[1] = in_page + take
                    p_off += take

            secs = sorted(seen_secs.items())
            pages = []
            skipped_blank_pages = 0
            for p_base in sorted(page_map.keys()):
                buf, max_end = page_map[p_base]
                aligned_len = ((max_end + min_prog - 1) // min_prog) * min_prog
                aligned_len = min(page_sz, max(min_prog, aligned_len))
                raw_page = bytes(buf[:aligned_len])
                # Skip all-0xFF blank pages (saves C3 Flash & speeds up full-chip .bin dumps!)
                if all(b == 0xFF for b in raw_page):
                    skipped_blank_pages += 1
                    continue
                pages.append((p_base, raw_page))
            if skipped_blank_pages:
                print(f"[C3-Offline] {reg.name}: skipped {skipped_blank_pages} blank (0xFF) page(s) to save Flash space.", flush=True)

            packed_regions.append({
                "region_start": reg.start,
                "load_addr": load_addr,
                "break_ptr": break_ptr,
                "sp": sp,
                "sb": sb,
                "pc_init": algo["pc_init"] & ~1,
                "pc_uninit": algo["pc_unInit"] & ~1,
                "pc_erase_sector": algo["pc_erase_sector"] & ~1,
                "pc_erase_all": algo.get("pc_eraseAll", 0xFFFFFFFF),
                "pc_program_page": algo["pc_program_page"] & ~1,
                "ram_buf": ram_buf,
                "page_sz": page_sz,
                "algo_bytes": algo_bytes,
                "secs": secs,
                "pages": pages,
            })

        # Serialize C3OF offline package binary
        HEADER_SIZE = 256
        REG_DESC_SIZE = 72
        cursor = HEADER_SIZE + len(packed_regions) * REG_DESC_SIZE
        reg_descs = bytearray()
        body_blobs = bytearray()

        for pr in packed_regions:
            algo_off = cursor
            algo_b = pr["algo_bytes"]
            body_blobs.extend(algo_b)
            cursor += len(algo_b)
            while cursor % 4 != 0:
                body_blobs.append(0xFF)
                cursor += 1

            sec_off = cursor
            for sa, ss in pr["secs"]:
                body_blobs.extend(struct.pack("<II", sa, ss))
                cursor += 8

            page_tbl_off = cursor
            data_cursor = page_tbl_off + len(pr["pages"]) * 12
            page_tbl = bytearray()
            page_data = bytearray()
            for p_addr, p_bytes in pr["pages"]:
                page_tbl.extend(struct.pack("<III", p_addr, data_cursor, len(p_bytes)))
                page_data.extend(p_bytes)
                data_cursor += len(p_bytes)
            body_blobs.extend(page_tbl)
            body_blobs.extend(page_data)
            cursor = data_cursor

            reg_descs.extend(struct.pack(
                "<18I",
                pr["region_start"], pr["load_addr"], pr["break_ptr"], pr["sp"], pr["sb"],
                pr["pc_init"], pr["pc_uninit"], pr["pc_erase_sector"], pr["pc_erase_all"],
                pr["pc_program_page"], pr["ram_buf"], pr["page_sz"],
                algo_off, len(algo_b), sec_off, len(pr["secs"]), page_tbl_off, len(pr["pages"]),
            ))

        payload = bytes(reg_descs) + bytes(body_blobs)
        total_size = HEADER_SIZE + len(payload)
        payload_crc = zlib.crc32(payload) & 0xFFFFFFFF
        flags = (0 if args.no_reset else 1) | (2 if args.chip_erase else 0) | (4 if args.lock_rdp else 0)
        t_bytes = args.target.encode("utf-8")[:47].ljust(48, b"\x00")
        fw_bytes = os.path.basename(args.file).encode("utf-8")[:63].ljust(64, b"\x00")
        header = struct.pack(
            "<8I",
            0x464F3343, 1, total_size, payload_crc, args.freq, len(packed_regions), flags, 0
        ) + t_bytes + fw_bytes + (b"\x00" * 112)
        assert len(header) == HEADER_SIZE
        pkg = header + payload

        print(
            f"[C3-Offline] Packed {os.path.basename(args.file)} ({total_fw_bytes / 1024.0:.1f} KB fw -> "
            f"{total_size / 1024.0:.1f} KB bundle, {len(packed_regions)} bank(s), SWD={args.freq // 1000000} MHz, CRC=0x{payload_crc:08X})",
            flush=True,
        )
        if getattr(args, "usb", False):
            print("[C3-Offline] Uploading via native USB Bulk (4 KB streaming)...", flush=True)
            t0 = time.time()
            iface = open_usb_vendor_iface(getattr(args, "uid", ""))
            if iface is None:
                print("[ERROR] No USB ESP32-S3 CMSIS-DAP probe found!", file=sys.stderr)
                sys.exit(1)
            try:
                iface.write([0x8D] + list(struct.pack("<I", len(pkg))))
                resp = iface.read()
                if not resp or len(resp) < 2 or resp[0] != 0x8D or resp[1] != 0x00:
                    print("[ERROR] ESP32-S3 rejected USB offline upload (update S3 firmware or device busy).", file=sys.stderr)
                    sys.exit(1)

                sent = 0
                last_pct = -1
                CHUNK = 4096
                while sent < len(pkg):
                    part = pkg[sent:sent + CHUNK]
                    iface.write(part)
                    sent += len(part)
                    ack = iface.read()
                    if not ack or len(ack) < 2 or ack[0] != 0x8E:
                        print(f"[ERROR] USB upload lost sync at {sent}/{len(pkg)}!", file=sys.stderr)
                        sys.exit(1)
                    if sent < len(pkg) and ack[1] != 0x00:
                        print(f"[ERROR] ESP32-S3 Flash write error at {sent}/{len(pkg)}!", file=sys.stderr)
                        sys.exit(1)
                    if sent >= len(pkg) and ack[1] != 0x01:
                        print("[ERROR] ESP32-S3 CRC32 verification failed after USB upload!", file=sys.stderr)
                        sys.exit(1)
                    pct = int((sent * 100) / len(pkg))
                    if pct != last_pct:
                        last_pct = pct
                        print(f"PROG_PROGRESS:{pct}", flush=True)

                dt = max(0.01, time.time() - t0)
                print(f"[C3-Offline] USB Upload & CRC32 verify SUCCESS in {dt:.2f}s ({(len(pkg) / 1024.0) / dt:.1f} KB/s)!", flush=True)
                print("[C3-Offline] You can now unplug PC and short-press BOOT button on ESP32-S3 to flash targets offline!", flush=True)
                return
            finally:
                try:
                    iface.close()
                except Exception:
                    pass

        print(f"[C3-Offline] Uploading to http://{args.ip}/api/offline/upload ...", flush=True)
        for attempt in range(1, 3):
            t0 = time.time()
            conn = http.client.HTTPConnection(args.ip, 80, timeout=30)
            try:
                conn.putrequest("POST", "/api/offline/upload")
                conn.putheader("Content-Type", "application/octet-stream")
                conn.putheader("Content-Length", str(len(pkg)))
                conn.putheader("Connection", "close")
                conn.endheaders()

                sent = 0
                last_pct = -1
                CHUNK = 4096
                while sent < len(pkg):
                    part = pkg[sent:sent + CHUNK]
                    conn.send(part)
                    sent += len(part)
                    pct = int((sent * 100) / len(pkg))
                    if pct != last_pct:
                        last_pct = pct
                        print(f"PROG_PROGRESS:{pct}", flush=True)

                resp = conn.getresponse()
                resp_body = resp.read().decode("utf-8", errors="ignore")
                conn.close()
                dt = max(0.01, time.time() - t0)
                if resp.status == 200 and '"ok":true' in resp_body:
                    print(f"[C3-Offline] Upload & CRC32 verify SUCCESS in {dt:.2f}s ({(len(pkg) / 1024.0) / dt:.1f} KB/s)!", flush=True)
                    print("[C3-Offline] You can now unplug PC and short-press BOOT button on ESP32 to flash targets offline!", flush=True)
                    return
                else:
                    print(f"[ERROR] ESP32 rejected upload (HTTP {resp.status}): {resp_body}", file=sys.stderr)
                    sys.exit(1)
            except (OSError, http.client.HTTPException) as e:
                try:
                    resp = conn.getresponse()
                    body = resp.read().decode("utf-8", errors="ignore")
                    print(f"[ERROR] ESP32 rejected upload (HTTP {resp.status}): {body}", file=sys.stderr)
                    sys.exit(1)
                except Exception:
                    pass
                try:
                    conn.close()
                except Exception:
                    pass
                if attempt < 2:
                    print(f"[WARN] Wi-Fi upload interrupted ({e}), retrying ({attempt + 1}/2)...", flush=True)
                    time.sleep(1.5)
                else:
                    print(f"[ERROR] Wi-Fi upload failed: {e}\n[HINT] Check if 192.168.x.x is online/not busy (reboot ESP32 if stuck) or switch to USB S3 upload.", file=sys.stderr)
                    sys.exit(1)

    if getattr(args, "usb", False):
        print(f"[C3-pyOCD] Connecting via native USB CMSIS-DAP (target={args.target}, SWD={args.freq} Hz)...")
    else:
        print(f"[C3-pyOCD] Connecting to {args.ip}:{args.port_dap} (target={args.target}, SWD={args.freq} Hz)...")
    with AutoConnectSession(args) as session:
        board = session.board
        target = board.target
        print(f"[C3-pyOCD] Connected! Target: {board.target_type} | DPIDR: 0x{target.dp.dpidr.idr:08X}")

        if args.cmd == "info":
            for i, core in target.cores.items():
                print(f"  Core {i}: {core.name} (state={core.get_state().name})")
            return

        if args.cmd in ("unlock", "lock"):
            is_lock = (args.cmd == "lock")
            tgt_l = args.target.lower()
            is_f1 = any(k in tgt_l for k in ("stm32f1", "stm32f0", "stm32f3", "gd32f1", "apm32f1"))
            is_f4 = any(k in tgt_l for k in ("stm32f4", "stm32f2", "stm32f7", "gd32f4"))
            is_g4 = any(k in tgt_l for k in ("stm32g4", "stm32l4", "stm32g0", "stm32wb", "stm32wl"))
            is_h7 = ("stm32h7" in tgt_l or tgt_l == "cortex_m")
            if not (is_f1 or is_f4 or is_g4 or is_h7):
                print(f"[ERROR] Wireless RDP {args.cmd} supports STM32H7/F4/F2/F7/F1/F0/F3/G4/L4/G0/WB/WL (got target={args.target}).", flush=True)
                sys.exit(1)

            print(f"[C3-pyOCD] Resetting & halting target before RDP {args.cmd}...", flush=True)
            try:
                target.reset_and_halt()
            except Exception as e:
                print(f"[C3-pyOCD] Note: reset_and_halt skipped ({e}), halting core...", flush=True)
                target.halt()

            if is_f1:
                FLASH_KEYR    = 0x40022004
                FLASH_OPTKEYR = 0x40022008
                FLASH_SR      = 0x4002200C
                FLASH_CR      = 0x40022010
                FLASH_OBR     = 0x4002201C
                OB_RDP_ADDR   = 0x1FFFF800
                is_f0_f3 = ("stm32f0" in tgt_l or "stm32f3" in tgt_l)
                unlock_val = 0x00AA if is_f0_f3 else 0x00A5

                obr = target.read32(FLASH_OBR)
                rdprt = (obr >> 1) & 0x1
                print(f"[C3-pyOCD] Current STM32F1/F0/F3 FLASH_OBR = 0x{obr:08X} (RDPRT = {rdprt})", flush=True)
                if not is_lock and rdprt == 0:
                    print("[C3-pyOCD] Chip is already UNLOCKED (RDPRT = 0). Nothing to do!", flush=True)
                    print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True)
                    return
                if is_lock and rdprt != 0:
                    print("[C3-pyOCD] Chip is already LOCKED (RDP Level 1). Nothing to do!", flush=True)
                    print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True)
                    return

                target.write32(FLASH_KEYR, 0x45670123); target.write32(FLASH_KEYR, 0xCDEF89AB)
                target.write32(FLASH_OPTKEYR, 0x45670123); target.write32(FLASH_OPTKEYR, 0xCDEF89AB)
                cr = target.read32(FLASH_CR)
                if (cr & 0x200) == 0:
                    print(f"[ERROR] Failed to unlock Option Bytes (FLASH_CR=0x{cr:08X})!", flush=True)
                    sys.exit(2)
                target.write32(FLASH_SR, 0x34)

                print("[C3-pyOCD] Erasing Option Bytes...", flush=True)
                print("ERASE_PROGRESS:25", flush=True)
                target.write32(FLASH_CR, (cr & ~0x3F) | 0x20)
                target.write32(FLASH_CR, (cr & ~0x3F) | 0x60)
                t0 = time.time()
                while time.time() - t0 < 15.0:
                    if (target.read32(FLASH_SR) & 0x1) == 0:
                        break
                    time.sleep(0.1)
                target.write32(FLASH_CR, cr & ~0x7F)
                target.write32(FLASH_SR, 0x34)

                if not is_lock:
                    print(f"[C3-pyOCD] Programming OB_RDP = 0x{unlock_val:04X} (triggers full Mass Erase)...", flush=True)
                    print("ERASE_PROGRESS:50", flush=True)
                    target.write32(FLASH_CR, (cr & ~0x3F) | 0x10)
                    target.write16(OB_RDP_ADDR, unlock_val)
                    t0 = time.time()
                    done = False
                    while time.time() - t0 < 30.0:
                        print(f"ERASE_PROGRESS:{min(95, 50 + int((time.time() - t0) * 8))}", flush=True)
                        time.sleep(0.25)
                        try:
                            if (target.read32(FLASH_SR) & 0x1) == 0:
                                done = True; break
                        except Exception:
                            pass
                    target.write32(FLASH_CR, cr & ~0x7F)
                    if not done:
                        print("[ERROR] Timed out waiting for Mass Erase!", flush=True); sys.exit(2)
                else:
                    print("[C3-pyOCD] Option Bytes erased (OB_RDP=0xFFFF -> RDP Level 1 ENABLED).", flush=True)

                try: target.reset()
                except Exception: pass
                print("[C3-pyOCD] NOTE: Power-cycle the STM32F1/F0/F3 board once so new Option Bytes latch!", flush=True)
                print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True)
                print(f"[C3-pyOCD] STM32F1/F0/F3 RDP {args.cmd.upper()} complete!", flush=True)
                return

            if is_f4:
                FLASH_OPTKEYR = 0x40023C08
                FLASH_SR      = 0x40023C0C
                FLASH_OPTCR   = 0x40023C14
                optcr = target.read32(FLASH_OPTCR)
                rdp = (optcr >> 8) & 0xFF
                print(f"[C3-pyOCD] Current STM32F4/F2/F7 FLASH_OPTCR = 0x{optcr:08X} (RDP = 0x{rdp:02X})", flush=True)
                if not is_lock and rdp == 0xAA:
                    print("[C3-pyOCD] Chip is already UNLOCKED (RDP=0xAA).", flush=True)
                    print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True); return
                if not is_lock and rdp == 0xCC:
                    print("[ERROR] Chip is in permanent RDP Level 2 (0xCC)!", flush=True); sys.exit(2)
                if is_lock and rdp != 0xAA:
                    print(f"[C3-pyOCD] Chip is already LOCKED (RDP=0x{rdp:02X}).", flush=True)
                    print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True); return
                if optcr & 0x1:
                    target.write32(FLASH_OPTKEYR, 0x08192A3B); target.write32(FLASH_OPTKEYR, 0x4C5D6E7F)
                    optcr = target.read32(FLASH_OPTCR)
                    if optcr & 0x1:
                        print(f"[ERROR] Failed to unlock FLASH_OPTCR (0x{optcr:08X})!", flush=True); sys.exit(2)
                new_rdp_byte = 0x55 if is_lock else 0xAA
                new_optcr = (optcr & 0xFFFF00FE) | (new_rdp_byte << 8) | 0x2
                print(f"[C3-pyOCD] Writing FLASH_OPTCR = 0x{new_optcr:08X} (RDP -> 0x{new_rdp_byte:02X})...", flush=True)
                target.write32(FLASH_OPTCR, new_optcr)
                t0 = time.time()
                done = False
                while time.time() - t0 < 45.0:
                    print(f"ERASE_PROGRESS:{min(95, int((time.time() - t0) * 6))}", flush=True)
                    time.sleep(0.3)
                    try:
                        if (target.read32(FLASH_SR) & (1 << 16)) == 0:
                            done = True; break
                    except Exception:
                        pass
                if not done:
                    print("[ERROR] Timed out waiting for STM32F4/F7 Option Byte write!", flush=True); sys.exit(2)
                try: target.reset()
                except Exception: pass
                print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True)
                print(f"[C3-pyOCD] STM32F4/F2/F7 RDP {args.cmd.upper()} complete (RDP=0x{new_rdp_byte:02X})!", flush=True)
                return

            if is_g4:
                FLASH_KEYR    = 0x40022008
                FLASH_OPTKEYR = 0x4002200C
                FLASH_SR      = 0x40022010
                FLASH_CR      = 0x40022014
                FLASH_OPTR    = 0x40022020
                optr = target.read32(FLASH_OPTR)
                rdp = optr & 0xFF
                print(f"[C3-pyOCD] Current STM32G4/L4/G0 FLASH_OPTR = 0x{optr:08X} (RDP = 0x{rdp:02X})", flush=True)
                if not is_lock and rdp == 0xAA:
                    print("[C3-pyOCD] Chip is already UNLOCKED (RDP=0xAA).", flush=True)
                    print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True); return
                if not is_lock and rdp == 0xCC:
                    print("[ERROR] Chip is in permanent RDP Level 2 (0xCC)!", flush=True); sys.exit(2)
                if is_lock and rdp != 0xAA:
                    print(f"[C3-pyOCD] Chip is already LOCKED (RDP=0x{rdp:02X}).", flush=True)
                    print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True); return
                target.write32(FLASH_KEYR, 0x45670123); target.write32(FLASH_KEYR, 0xCDEF89AB)
                target.write32(FLASH_OPTKEYR, 0x08192A3B); target.write32(FLASH_OPTKEYR, 0x4C5D6E7F)
                cr = target.read32(FLASH_CR)
                if cr & (1 << 30):
                    print(f"[ERROR] Failed to unlock FLASH_CR OPTLOCK (0x{cr:08X})!", flush=True); sys.exit(2)
                new_rdp_byte = 0x55 if is_lock else 0xAA
                target.write32(FLASH_OPTR, (optr & 0xFFFFFF00) | new_rdp_byte)
                target.write32(FLASH_CR, cr | (1 << 17))  # OPTSTRT
                t0 = time.time()
                done = False
                while time.time() - t0 < 45.0:
                    print(f"ERASE_PROGRESS:{min(95, int((time.time() - t0) * 6))}", flush=True)
                    time.sleep(0.3)
                    try:
                        if (target.read32(FLASH_SR) & (1 << 16)) == 0:
                            done = True; break
                    except Exception:
                        pass
                if not done:
                    print("[ERROR] Timed out waiting for STM32G4/L4/G0 Option Byte write!", flush=True); sys.exit(2)
                try: target.write32(FLASH_CR, cr | (1 << 27))  # OBL_LAUNCH
                except Exception: pass
                print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True)
                print(f"[C3-pyOCD] STM32G4/L4/G0 RDP {args.cmd.upper()} complete (RDP=0x{new_rdp_byte:02X})!", flush=True)
                return

            # STM32H7 unlock / lock
            FLASH_OPTKEYR   = 0x52002008
            FLASH_OPTCR     = 0x52002018
            FLASH_OPTSR_CUR = 0x5200201C
            FLASH_OPTSR_PRG = 0x52002020
            FLASH_OPTCCR    = 0x52002024

            optsr = target.read32(FLASH_OPTSR_CUR)
            rdp = (optsr >> 8) & 0xFF
            print(f"[C3-pyOCD] Current STM32H7 FLASH_OPTSR_CUR = 0x{optsr:08X} (RDP = 0x{rdp:02X})", flush=True)

            if not is_lock and rdp == 0xAA:
                print("[C3-pyOCD] Chip is already UNLOCKED (RDP Level 0 = 0xAA). Nothing to do!", flush=True)
                print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True); return
            if not is_lock and rdp == 0xCC:
                print("[ERROR] Chip is in RDP Level 2 (0xCC) — permanently locked in silicon, cannot be unlocked!", flush=True)
                sys.exit(2)
            if is_lock and rdp != 0xAA:
                print(f"[C3-pyOCD] Chip is already LOCKED (RDP = 0x{rdp:02X}). Nothing to do!", flush=True)
                print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True); return

            target.write32(FLASH_OPTCCR, 0x40000000)
            optcr = target.read32(FLASH_OPTCR)
            if optcr & 0x1:
                print("[C3-pyOCD] Unlocking FLASH_OPTCR via OPTKEYR...", flush=True)
                target.write32(FLASH_OPTKEYR, 0x08192A3B); target.write32(FLASH_OPTKEYR, 0x4C5D6E7F)
                optcr = target.read32(FLASH_OPTCR)
                if optcr & 0x1:
                    print(f"[ERROR] Failed to unlock FLASH_OPTCR (OPTCR=0x{optcr:08X})!", flush=True); sys.exit(2)

            new_rdp_byte = 0x55 if is_lock else 0xAA
            new_optsr = (optsr & 0xFFFF00FF) | (new_rdp_byte << 8)
            print(f"[C3-pyOCD] Programming FLASH_OPTSR_PRG = 0x{new_optsr:08X} (RDP -> 0x{new_rdp_byte:02X})...", flush=True)
            target.write32(FLASH_OPTSR_PRG, new_optsr)
            target.write32(FLASH_OPTCR, (optcr & ~0x1) | 0x2)

            t0 = time.time()
            done = False
            while time.time() - t0 < 60.0:
                print(f"ERASE_PROGRESS:{min(95, int((time.time() - t0) * 4.5))}", flush=True)
                time.sleep(0.5)
                try:
                    cur = target.read32(FLASH_OPTSR_CUR)
                    if (cur & 0x1) == 0:
                        done = True; break
                except Exception:
                    pass
            if not done:
                print("[ERROR] Timed out waiting for OPT_BUSY to clear!", flush=True); sys.exit(2)

            cur = target.read32(FLASH_OPTSR_CUR)
            new_rdp = (cur >> 8) & 0xFF
            opt_err = (cur >> 30) & 0x1
            print(f"[C3-pyOCD] New FLASH_OPTSR_CUR = 0x{cur:08X} (RDP = 0x{new_rdp:02X}, OPTCHANGEERR = {opt_err})", flush=True)
            if opt_err or new_rdp != new_rdp_byte:
                print("[ERROR] Option byte change did not complete cleanly! Try power-cycling the board.", flush=True); sys.exit(2)

            try: target.reset()
            except Exception: pass
            print("ERASE_PROGRESS:100", flush=True); print("PROG_PROGRESS:100", flush=True)
            print(f"[C3-pyOCD] STM32H7 RDP {args.cmd.upper()} complete (RDP = 0x{new_rdp:02X})!", flush=True)
            return

        if args.cmd == "erase":
            from pyocd.flash.eraser import FlashEraser
            print("[C3-pyOCD] Resetting & halting target before chip erase...", flush=True)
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
                        print("[ERROR] Use 'Unlock RDP (Mass Erase)' instead to unlock and erase the chip.", flush=True)
                        sys.exit(2)
                except Exception:
                    pass

            print("[C3-pyOCD] Executing FULL CHIP ERASE (all Flash banks)...", flush=True)
            print("ERASE_PROGRESS:15", flush=True)
            t0 = time.time()
            eraser = FlashEraser(session, FlashEraser.Mode.CHIP)
            eraser.erase()
            dt = time.time() - t0
            print("ERASE_PROGRESS:100", flush=True)
            print("PROG_PROGRESS:100", flush=True)
            print(f"[C3-pyOCD] Full chip erase complete in {dt:.2f}s!", flush=True)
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
            print(f"[C3-pyOCD] Flashing {args.file} ...", flush=True)

            used_0x88 = False
            if not getattr(args, "usb", False):
                try:
                    used_0x88 = flash_via_vendor_0x88(
                        session, target, args.file, args.base_address, args.chip_erase
                    )
                except Exception as e:
                    print(f"[C3-pyOCD] 0x88 FlashOS failed ({e}), falling back to standard pyOCD...", flush=True)
                    used_0x88 = False

            if not used_0x88:
                if not has_analyzer:
                    print("[C3-pyOCD] Pack has no on-chip CRC analyzer -> skipping slow Wi-Fi pre-read (direct sector erase).", flush=True)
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
