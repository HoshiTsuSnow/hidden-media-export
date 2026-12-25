#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Hidden media export
===================

Find video files that a disc hides from the normal directory view and export
them to disk. Reads ISO 9660 / Joliet structures directly from a CD/DVD device
or from an .iso image, so records with the directory bit cleared, tiny stub
entries and 32-bit clamped sizes are all handled.

Runs on Linux, macOS and Windows with the Python 3 standard library only.

    python3 hidden-media-export.py                 # browser GUI on 127.0.0.1
    python3 hidden-media-export.py --scan /dev/sr0
    python3 hidden-media-export.py --export /dev/sr0 -o ~/Videos/out

License: MIT
"""

from __future__ import annotations

import argparse
import glob
import hashlib
import json
import os
import re
import socket
import struct
import sys
import threading
import time
import webbrowser
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

VERSION = "1.0.0"
SECTOR = 2048
IS_WINDOWS = os.name == "nt"

MEDIA_EXTENSIONS = [
    "mp4", "m4v", "mkv", "webm", "avi", "divx", "mov", "wmv", "asf", "flv", "f4v",
    "mpg", "mpeg", "m2v", "vob", "ts", "m2ts", "mts", "rm", "rmvb", "3gp", "ogv", "ogm",
]

IMAGE_EXTENSIONS = (".iso", ".img", ".bin", ".nrg", ".mdf", ".udf")

REASON_TEXT = {
    "not-in-joliet": "不在 Joliet 目录视图中",
    "joliet-stub": "Joliet 中是小尺寸假条目",
    "hidden-flag": "目录记录带隐藏标志",
    "joliet-hidden-only": "仅在 Joliet 树中被隐藏",
    "multi-extent-unsupported": "多区段文件，暂不支持",
    "visible": "正常可见",
}


# ---------------------------------------------------------------------------
# source access
# ---------------------------------------------------------------------------

class SourceError(Exception):
    pass


class Source:
    """A readable disc surface: a block device or an image file."""

    def __init__(self, path, kind, size=0):
        self.path = path
        self.kind = kind
        self._size = int(size or 0)
        self.display = path
        try:
            self._file = open(path, "rb", buffering=0)
        except OSError as error:
            hint = ""
            if kind == "device":
                if IS_WINDOWS:
                    hint = " 若目标是原始光驱，请以管理员身份运行。"
                else:
                    hint = " 可能需要 root 权限，或把用户加入 cdrom 组。"
            raise SourceError("无法打开 %s：%s。%s" % (path, error.strerror or error, hint))

    # -- size -------------------------------------------------------------
    @property
    def size(self):
        return self._size

    def set_size(self, value):
        if value and value > 0:
            self._size = int(value)

    # -- reads ------------------------------------------------------------
    def read_at(self, offset, length):
        """Read `length` bytes at `offset`, widening to whole 2048-byte sectors.

        Raw optical devices reject unaligned offsets and lengths, so every read
        starts on a sector boundary and is sliced back down afterwards.
        """
        if length <= 0:
            return b""
        if offset < 0:
            raise SourceError("无效偏移 %d" % offset)
        start = offset - (offset % SECTOR)
        skip = offset - start
        need = skip + length
        count = ((need + SECTOR - 1) // SECTOR) * SECTOR
        self._file.seek(start)
        chunks = []
        got = 0
        while got < count:
            block = self._file.read(count - got)
            if not block:
                break
            chunks.append(block)
            got += len(block)
        data = b"".join(chunks)
        if len(data) < need:
            raise SourceError(
                "读取偏移 %d 时数据不足（需要 %d，实际 %d）；光盘可能已被弹出。"
                % (offset, length, max(0, len(data) - skip))
            )
        return data[skip:skip + length]

    def close(self):
        try:
            self._file.close()
        except Exception:
            pass

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()


def _windows_device_for(letter):
    return "\\\\.\\%s:" % letter.upper()


def _device_for_mount_point(mount_point):
    """On Linux, map a mount point back to its block device via /proc/mounts."""
    if IS_WINDOWS:
        drive = os.path.splitdrive(os.path.abspath(mount_point))[0]
        return _windows_device_for(drive[0]) if drive else None
    best = None
    best_len = -1
    try:
        with open("/proc/mounts", "r", encoding="utf-8", errors="replace") as handle:
            for line in handle:
                parts = line.split()
                if len(parts) < 2:
                    continue
                device, target = parts[0], parts[1].replace("\\040", " ")
                if target == mount_point or mount_point.startswith(target.rstrip("/") + "/"):
                    if len(target) > best_len:
                        best, best_len = device, len(target)
    except OSError:
        return None
    return best


def open_source(target):
    raw = (target or "").strip()
    if not raw:
        raise SourceError("请填写盘符、设备或镜像路径。")

    if IS_WINDOWS:
        if re.fullmatch(r"[A-Za-z]", raw):
            return Source(_windows_device_for(raw), "device")
        if re.fullmatch(r"[A-Za-z]:[\\/]?", raw):
            return Source(_windows_device_for(raw[0]), "device")

    path = os.path.abspath(raw) if not raw.startswith("/dev/") else raw
    if os.path.isfile(path):
        return Source(path, "image", os.path.getsize(path))
    if os.path.isdir(path):
        if IS_WINDOWS:
            import ctypes
            root = os.path.splitdrive(path)[0] + "\\"
            if ctypes.windll.kernel32.GetDriveTypeW(ctypes.c_wchar_p(root)) != 5:
                raise SourceError("“%s”所在磁盘不是光驱；请直接给 .iso 镜像或光驱盘符。" % raw)
        device = _device_for_mount_point(path)
        if device and os.path.exists(device):
            return Source(device, "device")
        raise SourceError("“%s”是文件夹；请改传设备（如 /dev/sr0）或 .iso 镜像。" % raw)
    if raw.startswith("/dev/"):
        return Source(raw, "device")
    if raw.lower().endswith(IMAGE_EXTENSIONS):
        raise SourceError("找不到镜像文件：%s" % raw)
    raise SourceError("无法打开“%s”：既不是可读的镜像，也不是光驱设备。" % raw)


def list_devices():
    devices = []
    if IS_WINDOWS:
        import ctypes
        kernel32 = ctypes.windll.kernel32
        for letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ":
            root = "%s:\\" % letter
            if not os.path.exists(root):
                continue
            if kernel32.GetDriveTypeW(ctypes.c_wchar_p(root)) != 5:  # DRIVE_CDROM
                continue
            devices.append({"path": "%s:" % letter, "label": root})
        return devices

    seen = set()
    for pattern in ("/dev/sr*", "/dev/cdrom", "/dev/dvd", "/dev/cdrw"):
        for path in sorted(glob.glob(pattern)):
            real = os.path.realpath(path)
            if real in seen or not os.path.exists(real):
                continue
            seen.add(real)
            devices.append({"path": path, "label": real})
    return devices


# ---------------------------------------------------------------------------
# ISO 9660 / Joliet
# ---------------------------------------------------------------------------

def _u16(data, offset):
    return data[offset] | (data[offset + 1] << 8)


def _u32(data, offset):
    return int.from_bytes(data[offset:offset + 4], "little")


def _decode_primary_name(raw):
    try:
        return raw.decode("gbk")
    except (UnicodeDecodeError, LookupError):
        return raw.decode("latin-1")


def _trim_volume_id(raw):
    raw = raw.split(b"\x00", 1)[0]
    try:
        text = raw.decode("gbk") if any(byte >= 0x80 for byte in raw) else raw.decode("ascii", "replace")
    except (UnicodeDecodeError, LookupError):
        text = raw.decode("latin-1")
    return text.strip(" \x00")


class Entry:
    __slots__ = ("path", "name", "extent", "size", "flags", "is_dir", "hidden",
                 "multi", "reason", "md5", "dest", "error", "probe", "bytes")

    def __init__(self, path, name, extent, size, flags, is_dir):
        self.path = path
        self.name = name
        self.extent = extent
        self.size = size
        self.flags = flags
        self.is_dir = is_dir
        self.hidden = False
        self.multi = False
        self.reason = ""
        self.md5 = ""
        self.dest = ""
        self.error = ""
        self.probe = None
        self.bytes = 0


def _parse_record(data, offset, joliet):
    length = data[offset]
    if length < 34 or offset + length > len(data):
        return None
    extent = _u32(data, offset + 2)
    size = _u32(data, offset + 10)
    flags = data[offset + 25]
    name_length = data[offset + 32]
    if offset + 33 + name_length > len(data):
        return None
    raw = data[offset + 33:offset + 33 + name_length]
    if name_length == 1 and raw[0] in (0, 1):
        return ("", extent, size, flags, True)
    if joliet:
        name = raw.decode("utf-16-be", "replace")
    else:
        name = _decode_primary_name(raw) if any(byte >= 0x80 for byte in raw) else raw.decode("ascii", "replace")
    if name.endswith(";1"):
        name = name[:-2]
    return (name, extent, size, flags, False)


def _looks_like_directory(source, block_size, extent, declared_size):
    """A directory record disguised as a small file still opens with '.\0'."""
    if declared_size <= 0 or declared_size > 65536:
        return 0
    try:
        head = source.read_at(extent * block_size, SECTOR)
    except Exception:
        return 0
    if len(head) < 34:
        return 0
    length = head[0]
    if length < 34 or length > SECTOR:
        return 0
    if not (head[25] & 0x02):
        return 0
    if _u32(head, 2) != extent:
        return 0
    if head[32] != 1 or head[33] not in (0, 1):
        return 0
    size = _u32(head, 10)
    if size <= 0 or size > 1024 * 1024:
        return 0
    return size


def _walk_tree(source, block_size, root_extent, root_size, joliet, limit=200000):
    entries = []
    seen = set()
    stack = [(root_extent, root_size, "")]
    guard = 0
    while stack:
        extent, size, prefix = stack.pop()
        key = (extent, size)
        if key in seen:
            continue
        seen.add(key)
        count = (size + SECTOR - 1) // SECTOR
        data = source.read_at(extent * block_size, count * SECTOR)
        offset = 0
        while offset < len(data):
            length = data[offset]
            if length == 0:
                offset = (offset // SECTOR + 1) * SECTOR
                continue
            if offset + length > len(data):
                break
            record = _parse_record(data, offset, joliet)
            offset += length
            if record is None:
                continue
            name, rec_extent, rec_size, flags, self_entry = record
            if self_entry:
                continue
            full = name if not prefix else prefix + "/" + name
            entry = Entry(full, name, rec_extent, rec_size, flags, bool(flags & 0x02))
            entry.hidden = bool(flags & 0x01)
            entry.multi = bool(flags & 0x80)
            entries.append(entry)
            if len(entries) > limit:
                raise SourceError("目录项超过上限，已中止")
            descend = entry.is_dir
            child_size = rec_size
            if not descend:
                disguised = _looks_like_directory(source, block_size, rec_extent, rec_size)
                if disguised:
                    descend = True
                    child_size = disguised
                    entry.is_dir = True
            if descend:
                stack.append((rec_extent, child_size, full))
            guard += 1
            if guard > limit * 4:
                raise SourceError("目录结构异常，已中止")
    return entries


def read_volume(source):
    try:
        descriptors = source.read_at(16 * SECTOR, 16 * SECTOR)
    except Exception as error:
        raise SourceError("无法读取卷结构：%s；目标可能不是数据光盘、已弹出，或需要更高权限。" % error)
    pvd = None
    svd = None
    for index in range(16):
        offset = index * SECTOR
        if descriptors[offset + 1:offset + 6] != b"CD001":
            continue
        kind = descriptors[offset]
        if kind == 1 and pvd is None:
            pvd = offset
        if kind == 2 and pvd is not None and svd is None:
            if descriptors[offset + 88] == 0x25:
                svd = offset
        if kind == 255:
            break
    if pvd is None:
        raise SourceError("第 16 扇区没有 ISO 9660 主卷描述符：这可能是 UDF 光盘、音频 CD 或空盘，暂不支持。")

    block_size = _u16(descriptors, pvd + 128) or SECTOR
    volume_space = _u32(descriptors, pvd + 80)
    root = _parse_record(descriptors, pvd + 156, False)
    if root is None:
        raise SourceError("主卷描述符损坏：缺少根目录记录。")

    volume = {
        "block_size": block_size,
        "volume_space": volume_space,
        "bytes": volume_space * block_size,
        "label": _trim_volume_id(descriptors[pvd + 40:pvd + 72]),
        "system": _trim_volume_id(descriptors[pvd + 8:pvd + 40]),
        "joliet": False,
        "primary": [],
        "joliet_entries": [],
    }
    volume["primary"] = _walk_tree(source, block_size, root[1], root[2], False)
    if svd is not None:
        jroot = _parse_record(descriptors, svd + 156, True)
        if jroot is not None:
            volume["joliet"] = True
            volume["joliet_entries"] = _walk_tree(source, block_size, jroot[1], jroot[2], True)

    if source.size == 0 and volume["bytes"] > 0:
        source.set_size(volume["bytes"])
    return volume


# ---------------------------------------------------------------------------
# detection
# ---------------------------------------------------------------------------

def extension_of(name):
    dot = name.rfind(".")
    if dot <= 0 or dot == len(name) - 1:
        return ""
    return name[dot + 1:].lower()


def classify(volume, extensions=None):
    allowed = {ext.strip().lstrip(".").lower() for ext in (extensions or MEDIA_EXTENSIONS) if ext.strip()}
    joliet = {}
    if volume["joliet"]:
        for entry in volume["joliet_entries"]:
            if entry.is_dir:
                continue
            joliet.setdefault(entry.path.replace("\\", "/").strip("/").lower(), entry)

    hidden = []
    visible = []
    seen = set()

    def push(entry, reason):
        key = (entry.extent, entry.size)
        if key in seen:
            return
        seen.add(key)
        entry.reason = reason
        entry.hidden = reason != "visible"
        (visible if reason == "visible" else hidden).append(entry)

    for entry in volume["primary"]:
        if entry.is_dir or extension_of(entry.name) not in allowed:
            continue
        if entry.multi:
            push(entry, "multi-extent-unsupported")
            continue
        twin = joliet.get(entry.path.replace("\\", "/").strip("/").lower())
        if not volume["joliet"]:
            reason = "hidden-flag" if entry.hidden else "visible"
        elif twin is None:
            reason = "not-in-joliet"
        elif twin.extent != entry.extent or twin.size != entry.size:
            reason = "joliet-stub"
        elif twin.hidden or entry.hidden:
            reason = "hidden-flag"
        else:
            reason = "visible"
        push(entry, reason)

    if volume["joliet"]:
        for entry in volume["joliet_entries"]:
            if entry.is_dir or entry.multi or not entry.hidden:
                continue
            if extension_of(entry.name) not in allowed:
                continue
            push(entry, "joliet-hidden-only")

    hidden.sort(key=lambda item: item.extent)
    visible.sort(key=lambda item: item.extent)
    resolve_sizes(volume, hidden)
    return hidden, visible


def _container_length(read_at, limit):
    """End of the last valid MP4 box, or `limit` when it is not an MP4."""
    try:
        head = read_at(0, 16)
    except Exception:
        return limit
    if len(head) < 12 or head[4:8] != b"ftyp":
        return limit
    position = 0
    for _ in range(64):
        if position + 8 > limit:
            break
        try:
            header = read_at(position, 16)
        except Exception:
            break
        if len(header) < 8:
            break
        size = struct.unpack(">I", header[0:4])[0]
        header_size = 8
        if size == 1:
            if len(header) < 16:
                break
            size = struct.unpack(">Q", header[8:16])[0]
            header_size = 16
        elif size == 0:
            break
        if size < header_size or position + size > limit:
            break
        position += size
    return position if position > 0 else limit


def resolve_sizes(volume, items):
    """Repair sizes clamped to 2 GB - 1 by a 32-bit authoring tool."""
    disc_bytes = volume["bytes"]
    block = volume["block_size"]
    for index, item in enumerate(items):
        start = item.extent * block
        clamped = item.size >= 2147483647
        overflows = start + item.size > disc_bytes
        if not clamped and not overflows:
            continue
        limit = disc_bytes - start
        for later in items[index + 1:]:
            next_start = later.extent * block
            if next_start > start and next_start - start < limit:
                limit = next_start - start
                break
        if limit <= 0:
            continue
        real = _container_length(lambda off, length: volume["_source"].read_at(start + off, length), limit)
        item.size = real if 0 < real <= limit else limit


# ---------------------------------------------------------------------------
# media probe
# ---------------------------------------------------------------------------

def _be32(data, offset):
    return struct.unpack(">I", data[offset:offset + 4])[0]


def _boxes(data, start, end):
    position = start
    while position + 8 <= end:
        size = _be32(data, position)
        kind = data[position + 4:position + 8].decode("latin1")
        header = 8
        if size == 1:
            size = struct.unpack(">Q", data[position + 8:position + 16])[0]
            header = 16
        elif size == 0:
            size = end - position
        if size < header or position + size > end:
            return
        yield kind, position, position + header, position + size
        position += size


def _find_boxes(data, start, end, path):
    """Return (kind, content_start, content_end) for boxes matching `path`."""
    current = [("", start, end)]
    for name in path:
        nxt = []
        for _, content_start, content_end in current:
            for kind, _, child_start, child_end in _boxes(data, content_start, content_end):
                if kind == name:
                    nxt.append((kind, child_start, child_end))
        current = nxt
        if not current:
            return []
    return current


def probe_media(read_at, size):
    """Identify the container and, for MP4, verify the samples are plaintext."""
    result = {"container": "unknown", "duration": 0.0, "width": 0, "height": 0,
              "codec": "", "audio": "", "plaintext": None, "detail": ""}
    if size < 16:
        return result
    try:
        head = read_at(0, min(64, size))
    except Exception:
        return result
    if len(head) >= 8 and head[4:8] == b"ftyp":
        return _probe_mp4(read_at, size)
    magic = None
    if head[:4] == b"\x1aE\xdf\xa3":
        magic = "matroska"
    elif head[:4] == b"RIFF" and head[8:12] == b"AVI ":
        magic = "avi"
    elif head[:4] == b"\x00\x00\x01\xba":
        magic = "mpeg-ps"
    elif head[:3] == b"FLV":
        magic = "flv"
    elif head[0:4] == b"\x30\x26\xb2\x75":
        magic = "asf"
    elif head[:4] == b".RMF":
        magic = "realmedia"
    if magic:
        result["container"] = magic
        result["detail"] = "recognized %s container" % magic
    return result


def _probe_mp4(read_at, size):
    result = {"container": "mp4", "duration": 0.0, "width": 0, "height": 0,
              "codec": "", "audio": "", "plaintext": None, "detail": ""}
    top = []
    position = 0
    while position + 8 <= size and len(top) < 128:
        header = read_at(position, min(32, size - position))
        if len(header) < 8:
            break
        box_size = _be32(header, 0)
        kind = header[4:8].decode("latin1")
        box_header = 8
        if box_size == 1:
            if len(header) < 16:
                break
            box_size = struct.unpack(">Q", header[8:16])[0]
            box_header = 16
        elif box_size == 0:
            box_size = size - position
        if box_size < box_header or position + box_size > size:
            break
        top.append((kind, position + box_header, position + box_size))
        position += box_size

    moov = next((box for box in top if box[0] == "moov"), None)
    mdat = next((box for box in top if box[0] == "mdat"), None)
    if not moov or not mdat:
        result["plaintext"] = False
        result["detail"] = "missing moov or mdat box"
        return result
    moov_size = moov[2] - moov[1]
    if moov_size > 16 * 1024 * 1024:
        result["detail"] = "moov box too large to inspect"
        return result
    moov_data = read_at(moov[1], moov_size)

    header_boxes = _find_boxes(moov_data, 0, len(moov_data), ["mvhd"])
    if header_boxes:
        start = header_boxes[0][1]
        version = moov_data[start]
        if version == 1:
            timescale = _be32(moov_data, start + 20)
            duration = struct.unpack(">Q", moov_data[start + 24:start + 32])[0]
        else:
            timescale = _be32(moov_data, start + 12)
            duration = _be32(moov_data, start + 16)
        if timescale:
            result["duration"] = duration / timescale

    tracks = _find_boxes(moov_data, 0, len(moov_data), ["trak"])
    for track in tracks:
        handler = _find_boxes(moov_data, track[1], track[2], ["mdia", "hdlr"])
        kind = moov_data[handler[0][1] + 8:handler[0][1] + 12] if handler else b""
        stsd = _find_boxes(moov_data, track[1], track[2], ["mdia", "minf", "stbl", "stsd"])
        if not stsd:
            continue
        fmt = moov_data[stsd[0][1] + 12:stsd[0][1] + 16].decode("latin1")
        if kind == b"vide" and not result["codec"]:
            result["codec"] = fmt
            result["width"] = struct.unpack(">H", moov_data[stsd[0][1] + 40:stsd[0][1] + 42])[0]
            result["height"] = struct.unpack(">H", moov_data[stsd[0][1] + 42:stsd[0][1] + 44])[0]
        elif kind == b"soun" and not result["audio"]:
            result["audio"] = fmt

    for track in tracks:
        handler = _find_boxes(moov_data, track[1], track[2], ["mdia", "hdlr"])
        kind = moov_data[handler[0][1] + 8:handler[0][1] + 12] if handler else b""
        if kind != b"vide":
            continue
        stsz = _find_boxes(moov_data, track[1], track[2], ["mdia", "minf", "stbl", "stsz"])
        stco = _find_boxes(moov_data, track[1], track[2], ["mdia", "minf", "stbl", "stco"])
        if not stsz or not stco:
            break
        count = _be32(moov_data, stsz[0][1] + 8)
        first_size = _be32(moov_data, stsz[0][1] + 12)
        first_offset = _be32(moov_data, stco[0][1] + 8)
        if count > 0 and first_size >= 5 and first_offset + first_size <= size:
            probe_length = min(first_size, 1024 * 1024)
            sample = read_at(first_offset, probe_length)
            position = 0
            units = 0
            valid = True
            while position + 5 <= len(sample):
                unit = _be32(sample, position)
                if unit < 1 or position + 4 + unit > first_size:
                    valid = False
                    break
                unit_type = sample[position + 4] & 0x1F
                if not 0 < unit_type < 24:
                    valid = False
                    break
                position += 4 + unit
                units += 1
                if units > 64:
                    break
            exact = first_size <= probe_length
            result["plaintext"] = bool(valid and units > 0 and (not exact or position == first_size))
        break

    result["detail"] = "MP4 %s/%s %dx%d" % (
        result["codec"] or "?", result["audio"] or "?", result["width"], result["height"])
    return result


# ---------------------------------------------------------------------------
# export
# ---------------------------------------------------------------------------

CHUNK = 1024 * 1024
INVALID_CHARS = re.compile(r'[<>:"/\\|?*\x00-\x1f]')


def sanitize_segment(value):
    cleaned = INVALID_CHARS.sub("_", str(value)).replace("\ufffd", "")
    cleaned = cleaned.strip().rstrip(". ")
    if not cleaned:
        cleaned = "unnamed"
    if cleaned.lower() in ("con", "prn", "aux", "nul"):
        cleaned = "_" + cleaned
    return cleaned[:96]


def format_bytes(value):
    value = float(value or 0)
    for unit in ("B", "KiB", "MiB", "GiB", "TiB"):
        if value < 1024 or unit == "TiB":
            return ("%.0f %s" % (value, unit)) if (unit == "B" or value >= 100) else ("%.1f %s" % (value, unit))
        value /= 1024.0
    return "%.1f TiB" % value


def write_preflight(directory):
    """Create the directory and prove it is writable; returns an error or None."""
    try:
        os.makedirs(directory, exist_ok=True)
        probe = os.path.join(directory, ".hmx-write-%s.tmp" % os.getpid())
        with open(probe, "wb") as handle:
            handle.write(b"\0")
        os.unlink(probe)
        return None
    except OSError as error:
        return error.strerror or str(error)


def pick_name(directory, name, used):
    safe = sanitize_segment(name)
    base, ext = os.path.splitext(safe)
    candidate = safe
    index = 2
    while candidate.lower() in used or os.path.exists(os.path.join(directory, candidate)):
        candidate = "%s (%d)%s" % (base, index, ext)
        index += 1
    used.add(candidate.lower())
    return candidate


def export_items(source, volume, items, output_dir, progress=None, cancel=None, probe=True):
    block = volume["block_size"]
    used = set()
    os.makedirs(output_dir, exist_ok=True)
    for index, item in enumerate(items):
        if cancel is not None and cancel.is_set():
            break
        part = None
        try:
            file_name = pick_name(output_dir, item.name, used)
            dest = os.path.join(output_dir, file_name)
            part = dest + ".part"
            digest = hashlib.md5()
            written = 0
            with open(part, "wb") as output:
                while written < item.size:
                    if cancel is not None and cancel.is_set():
                        raise RuntimeError("已取消")
                    length = min(CHUNK, item.size - written)
                    chunk = source.read_at(item.extent * block + written, length)
                    output.write(chunk)
                    digest.update(chunk)
                    written += len(chunk)
                    if progress is not None:
                        progress(index, len(items), item.name, written, item.size)
            os.replace(part, dest)
            item.dest = dest
            item.md5 = digest.hexdigest()
            item.bytes = written
            if probe:
                try:
                    with open(dest, "rb") as handle:
                        def reader(offset, length, handle=handle):
                            handle.seek(offset)
                            return handle.read(length)
                        item.probe = probe_media(reader, os.path.getsize(dest))
                except Exception as error:
                    item.error = "校验失败：%s" % error
        except Exception as error:
            item.error = str(error)
            try:
                if part and os.path.exists(part):
                    os.unlink(part)
            except Exception:
                pass
    return items


# ---------------------------------------------------------------------------
# GUI (browser based, no toolkit dependency)
# ---------------------------------------------------------------------------

PAGE = r"""<!DOCTYPE html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>隐藏视频导出</title>
<style>
  :root {
    color-scheme: light dark;
    --bg: #f6f7f9; --panel: #ffffff; --line: #e3e6ea; --text: #1c1f23;
    --muted: #6b7280; --accent: #2563eb; --ok: #15803d; --warn: #b45309;
  }
  @media (prefers-color-scheme: dark) {
    :root { --bg: #16181c; --panel: #1e2126; --line: #2c3138; --text: #e6e8ea;
            --muted: #9aa3ad; --accent: #4f8df7; --ok: #4ade80; --warn: #fbbf24; }
  }
  * { box-sizing: border-box; }
  body { margin: 0; background: var(--bg); color: var(--text);
         font: 14px/1.5 system-ui, "Segoe UI", "Noto Sans CJK SC", sans-serif; }
  header { padding: 18px 22px 12px; }
  h1 { margin: 0; font-size: 19px; font-weight: 600; }
  .sub { color: var(--muted); font-size: 12px; margin-top: 2px; }
  main { padding: 0 22px 24px; display: grid; gap: 14px; }
  .panel { background: var(--panel); border: 1px solid var(--line); border-radius: 10px; padding: 14px 16px; }
  .row { display: flex; gap: 10px; align-items: center; flex-wrap: wrap; }
  label { color: var(--muted); font-size: 12px; }
  input[type=text] { flex: 1 1 260px; min-width: 180px; padding: 8px 10px; border-radius: 8px;
                     border: 1px solid var(--line); background: var(--bg); color: var(--text); }
  button { padding: 8px 14px; border-radius: 8px; border: 1px solid var(--line);
           background: var(--panel); color: var(--text); cursor: pointer; font-size: 13px; }
  button.primary { background: var(--accent); border-color: var(--accent); color: #fff; }
  button:disabled { opacity: .5; cursor: default; }
  .chips { display: flex; gap: 8px; flex-wrap: wrap; margin-top: 8px; }
  .chip { border: 1px solid var(--line); border-radius: 999px; padding: 4px 10px; font-size: 12px;
          cursor: pointer; color: var(--muted); }
  .chip:hover { border-color: var(--accent); color: var(--accent); }
  table { width: 100%; border-collapse: collapse; font-size: 13px; }
  th, td { text-align: left; padding: 7px 8px; border-bottom: 1px solid var(--line); }
  th { color: var(--muted); font-weight: 500; font-size: 12px; }
  td.num { text-align: right; font-variant-numeric: tabular-nums; }
  .tag { font-size: 11px; padding: 1px 7px; border-radius: 999px; border: 1px solid var(--line); }
  .tag.hide { color: var(--warn); border-color: var(--warn); }
  .tag.ok { color: var(--ok); border-color: var(--ok); }
  .bar { height: 8px; background: var(--line); border-radius: 999px; overflow: hidden; }
  .bar > i { display: block; height: 100%; width: 0; background: var(--accent); transition: width .2s; }
  .muted { color: var(--muted); }
  pre { margin: 8px 0 0; max-height: 180px; overflow: auto; background: var(--bg);
        border: 1px solid var(--line); border-radius: 8px; padding: 10px; font-size: 12px; }
  .grid2 { display: grid; grid-template-columns: 1fr 1fr; gap: 14px; }
  @media (max-width: 760px) { .grid2 { grid-template-columns: 1fr; } }
</style>
</head>
<body>
<header>
  <h1>隐藏视频导出</h1>
  <div class="sub">读取 ISO 9660 / Joliet 结构，导出被隐藏的视频 · 本机运行，不上传任何数据</div>
</header>
<main>
  <section class="panel">
    <div class="row">
      <label for="target">光盘设备或镜像</label>
      <input id="target" type="text" placeholder="/dev/sr0 或 /path/to/disc.iso">
      <button id="scan" class="primary">扫描</button>
    </div>
    <div class="chips" id="devices"></div>
  </section>

  <section class="panel">
    <div class="row" style="justify-content: space-between">
      <div class="muted" id="summary">尚未扫描</div>
      <div class="row">
        <label><input id="probe" type="checkbox" checked> 校验 MP4</label>
        <label><input id="visible" type="checkbox"> 含可见项</label>
      </div>
    </div>
    <table>
      <thead><tr><th style="width:28px"></th><th>文件</th><th class="num">大小</th>
      <th>状态</th><th>原因</th></tr></thead>
      <tbody id="rows"><tr><td colspan="5" class="muted">先选择目标并扫描</td></tr></tbody>
    </table>
  </section>

  <section class="panel">
    <div class="row">
      <label for="outdir">导出到</label>
      <input id="outdir" type="text" placeholder="~/Videos/隐藏视频导出">
      <button id="export" class="primary" disabled>导出选中</button>
      <button id="cancel" disabled>停止</button>
      <button id="open">打开目录</button>
    </div>
    <div style="margin-top:12px" class="bar"><i id="progress"></i></div>
    <div class="muted" id="status" style="margin-top:6px">空闲</div>
    <pre id="log"></pre>
  </section>
</main>
<script>
const $ = (id) => document.getElementById(id);
let items = [];

function log(line) {
  const el = $('log');
  el.textContent += line + "\n";
  el.scrollTop = el.scrollHeight;
}
function fmt(n) {
  const units = ['B','KiB','MiB','GiB','TiB'];
  let v = n, i = 0;
  while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
  return (v >= 100 || i === 0 ? Math.round(v) : v.toFixed(1)) + ' ' + units[i];
}
async function api(path, body) {
  const res = await fetch(path, {
    method: body ? 'POST' : 'GET',
    headers: body ? {'Content-Type': 'application/json'} : {},
    body: body ? JSON.stringify(body) : undefined,
  });
  return res.json();
}
async function loadDevices() {
  const data = await api('/api/devices');
  const box = $('devices');
  box.innerHTML = '';
  (data.devices || []).forEach((device) => {
    const chip = document.createElement('span');
    chip.className = 'chip';
    chip.textContent = device.path + (device.label && device.label !== device.path ? ' · ' + device.label : '');
    chip.onclick = () => { $('target').value = device.path; };
    box.appendChild(chip);
  });
  if (!data.devices || !data.devices.length) {
    box.innerHTML = '<span class="muted">未检测到光驱，可直接填镜像路径</span>';
  }
}
async function scan() {
  const target = $('target').value.trim();
  if (!target) { log('请先填写设备或镜像路径'); return; }
  $('scan').disabled = true;
  $('summary').textContent = '扫描中…';
  try {
    const data = await api('/api/scan', { target });
    if (!data.ok) { $('summary').textContent = '扫描失败'; log('错误：' + data.error); return; }
    items = data.items;
    render(data);
  } catch (e) {
    log('扫描异常：' + e);
  } finally {
    $('scan').disabled = false;
  }
}
function render(data) {
  const rows = $('rows');
  rows.innerHTML = '';
  $('summary').textContent = `${data.volume.label || '(无卷标)'} · ${fmt(data.volume.bytes)} · ` +
    `隐藏 ${data.counts.hidden} / 共 ${data.counts.media}`;
  if (!items.length) {
    rows.innerHTML = '<tr><td colspan="5" class="muted">没有找到媒体文件</td></tr>';
    $('export').disabled = true;
    return;
  }
  items.forEach((item, index) => {
    const tr = document.createElement('tr');
    const check = item.hidden || $('visible').checked;
    tr.innerHTML = `<td><input type="checkbox" data-i="${index}" ${check ? 'checked' : ''}></td>
      <td>${escapeHtml(item.name)}</td><td class="num">${fmt(item.size)}</td>
      <td><span class="tag ${item.hidden ? 'hide' : 'ok'}">${item.hidden ? '隐藏' : '可见'}</span></td>
      <td class="muted">${escapeHtml(item.reason_text)}</td>`;
    rows.appendChild(tr);
  });
  $('export').disabled = false;
}
function escapeHtml(text) {
  return String(text).replace(/[&<>"]/g, (c) => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));
}
async function startExport() {
  const chosen = [...document.querySelectorAll('#rows input[type=checkbox]:checked')]
    .map((box) => items[Number(box.dataset.i)]).filter(Boolean);
  if (!chosen.length) { log('请先勾选要导出的文件'); return; }
  const payload = {
    target: $('target').value.trim(),
    outdir: $('outdir').value.trim(),
    probe: $('probe').checked,
    paths: chosen.map((item) => item.path),
  };
  $('export').disabled = true;
  $('cancel').disabled = false;
  $('progress').style.width = '0%';
  log('开始导出 ' + chosen.length + ' 个文件…');
  const data = await api('/api/export', payload);
  if (!data.ok) { log('错误：' + data.error); $('export').disabled = false; $('cancel').disabled = true; return; }
  poll();
}
async function cancelExport() {
  await api('/api/cancel', {});
  log('正在停止…');
}
async function poll() {
  const state = await api('/api/status');
  if (state.progress !== undefined) $('progress').style.width = Math.max(0, Math.min(100, state.progress)) + '%';
  if (state.status) $('status').textContent = state.status;
  (state.lines || []).forEach((line) => { if (!seen.has(line)) { seen.add(line); log(line); } });
  if (state.running) { setTimeout(poll, 400); return; }
  $('export').disabled = false;
  $('cancel').disabled = true;
  if (state.result) {
    (state.result.exported || []).forEach((entry) => {
      const extra = entry.plaintext === true ? ' · 明文可播' : entry.plaintext === false ? ' · 结构异常' : '';
      log(`完成 ${entry.file} (${fmt(entry.bytes)})${extra}`);
    });
    (state.result.failed || []).forEach((entry) => log(`失败 ${entry.name}：${entry.error}`));
    $('status').textContent = `完成：成功 ${state.result.ok}，失败 ${state.result.failed_count}`;
  }
}
const seen = new Set();
async function openDir() {
  await api('/api/open', { dir: $('outdir').value.trim() });
}
$('scan').onclick = scan;
$('export').onclick = startExport;
$('cancel').onclick = cancelExport;
$('open').onclick = openDir;
$('visible').onchange = () => { if (items.length) render({volume: {label: '', bytes: 0}, counts: {hidden: items.filter(i=>i.hidden).length, media: items.length}}); };
loadDevices();
$('outdir').value = '~/Videos/隐藏视频导出';
</script>
</body>
</html>
"""


class GuiState:
    def __init__(self):
        self.lock = threading.Lock()
        self.running = False
        self.progress = 0.0
        self.status = "空闲"
        self.lines = []
        self.result = None
        self.cancel = threading.Event()
        self.scan = None

    def add_line(self, line):
        with self.lock:
            self.lines.append(line)
            if len(self.lines) > 400:
                del self.lines[:200]

    def snapshot(self):
        with self.lock:
            return {
                "running": self.running,
                "progress": self.progress,
                "status": self.status,
                "lines": list(self.lines),
                "result": self.result,
            }


def _default_output_dir():
    home = os.path.expanduser("~")
    videos = os.path.join(home, "Videos")
    if not os.path.isdir(videos):
        videos = home
    return os.path.join(videos, "隐藏视频导出")


def _expand(path):
    path = (path or "").strip()
    if not path:
        path = _default_output_dir()
    return os.path.abspath(os.path.expanduser(path))


def run_scan(target):
    with open_source(target) as source:
        volume = read_volume(source)
        volume["_source"] = source
        hidden, visible = classify(volume)
        items = []
        for entry in hidden + visible:
            items.append({
                "path": entry.path,
                "name": entry.name,
                "size": entry.size,
                "extent": entry.extent,
                "hidden": entry.hidden,
                "reason": entry.reason,
                "reason_text": REASON_TEXT.get(entry.reason, entry.reason),
            })
        return {
            "ok": True,
            "volume": {
                "label": volume["label"],
                "system": volume["system"],
                "bytes": volume["bytes"],
                "joliet": volume["joliet"],
                "block_size": volume["block_size"],
            },
            "counts": {
                "media": len(items),
                "hidden": len(hidden),
                "visible": len(visible),
            },
            "items": items,
        }


def make_handler(state):
    class Handler(BaseHTTPRequestHandler):
        server_version = "HiddenMediaExport/" + VERSION

        def log_message(self, fmt, *args):
            pass

        def _send(self, payload, code=200, text=False):
            body = payload.encode("utf-8") if text else json.dumps(payload, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "text/html; charset=utf-8" if text else "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def _body(self):
            length = int(self.headers.get("Content-Length") or 0)
            if not length:
                return {}
            try:
                return json.loads(self.rfile.read(length).decode("utf-8"))
            except Exception:
                return {}

        def do_GET(self):
            path = self.path.split("?")[0]
            if path in ("/", "/index.html"):
                self._send(PAGE, text=True)
            elif path == "/api/devices":
                self._send({"devices": list_devices()})
            elif path == "/api/status":
                self._send(state.snapshot())
            else:
                self._send({"ok": False, "error": "not found"}, 404)

        def do_POST(self):
            path = self.path.split("?")[0]
            body = self._body()
            if path == "/api/scan":
                try:
                    self._send(run_scan(body.get("target", "")))
                except Exception as error:
                    self._send({"ok": False, "error": str(error)})
            elif path == "/api/export":
                self._start_export(body)
            elif path == "/api/cancel":
                state.cancel.set()
                self._send({"ok": True})
            elif path == "/api/open":
                self._open(body.get("dir", ""))
                self._send({"ok": True})
            else:
                self._send({"ok": False, "error": "not found"}, 404)

        def _open(self, directory):
            directory = _expand(directory)
            try:
                if IS_WINDOWS:
                    os.startfile(directory)  # type: ignore[attr-defined]
                elif sys.platform == "darwin":
                    os.system('open "%s"' % directory)
                else:
                    os.system('xdg-open "%s" >/dev/null 2>&1 &' % directory)
            except Exception:
                pass

        def _start_export(self, body):
            if state.running:
                self._send({"ok": False, "error": "已有导出任务在运行"})
                return
            target = (body.get("target") or "").strip()
            outdir = _expand(body.get("outdir"))
            probe = bool(body.get("probe", True))
            wanted = body.get("paths") or []
            try:
                error = write_preflight(outdir)
                if error:
                    raise RuntimeError("导出目录不可写：%s（%s）" % (outdir, error))
            except Exception as exc:
                self._send({"ok": False, "error": str(exc)})
                return

            state.cancel.clear()
            state.running = True
            state.progress = 0.0
            state.status = "准备导出…"
            state.result = None
            state.lines = []

            def worker():
                try:
                    with open_source(target) as source:
                        volume = read_volume(source)
                        volume["_source"] = source
                        hidden, visible = classify(volume)
                        selected = [entry for entry in hidden + visible if entry.path in set(wanted)]
                        if not selected:
                            raise RuntimeError("没有可导出的文件")
                        total = sum(entry.size for entry in selected) or 1

                        def on_progress(index, count, name, done, size_of):
                            done_total = sum(entry.size for entry in selected[:index]) + done
                            state.progress = done_total * 100.0 / total
                            state.status = "导出 %d/%d：%s（%s / %s）" % (
                                index + 1, count, name, format_bytes(done), format_bytes(size_of))

                        state.add_line("开始导出 %d 个文件到 %s" % (len(selected), outdir))
                        export_items(source, volume, selected, outdir, on_progress, state.cancel, probe)
                        exported = []
                        failed = []
                        for entry in selected:
                            if entry.error:
                                failed.append({"name": entry.name, "error": entry.error})
                            else:
                                probed = entry.probe or {}
                                exported.append({
                                    "file": entry.dest,
                                    "source": entry.path,
                                    "bytes": entry.bytes,
                                    "md5": entry.md5,
                                    "duration": probed.get("duration"),
                                    "width": probed.get("width"),
                                    "height": probed.get("height"),
                                    "codec": probed.get("codec"),
                                    "plaintext": probed.get("plaintext"),
                                })
                        state.result = {
                            "ok": len(exported),
                            "failed_count": len(failed),
                            "exported": exported,
                            "failed": failed,
                            "outdir": outdir,
                        }
                        state.status = "完成：成功 %d，失败 %d" % (len(exported), len(failed))
                        state.progress = 100.0
                except Exception as exc:
                    state.add_line("错误：%s" % exc)
                    state.status = "失败"
                finally:
                    state.running = False

            threading.Thread(target=worker, daemon=True).start()
            self._send({"ok": True})

    return Handler


def run_gui(port=0, open_browser=True):
    state = GuiState()
    handler = make_handler(state)
    server = ThreadingHTTPServer(("127.0.0.1", port), handler)
    actual = server.server_address[1]
    url = "http://127.0.0.1:%d/" % actual
    print("隐藏视频导出 %s  服务已启动：%s" % (VERSION, url))
    print("按 Ctrl+C 退出。")
    if open_browser:
        threading.Timer(0.6, lambda: webbrowser.open(url)).start()
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n已退出。")
    finally:
        server.server_close()


# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------

def cli_scan(args):
    data = run_scan(args.scan)
    if args.json:
        print(json.dumps(data, ensure_ascii=False, indent=2))
        return 0
    volume = data["volume"]
    print("目标   %s" % args.scan)
    print("卷标   %s" % (volume["label"] or "(无卷标)"))
    print("大小   %s   %s" % (format_bytes(volume["bytes"]), "含 Joliet" if volume["joliet"] else "无 Joliet"))
    print("媒体   %d 个：隐藏 %d，可见 %d" % (data["counts"]["media"], data["counts"]["hidden"], data["counts"]["visible"]))
    for item in data["items"]:
        if not item["hidden"]:
            continue
        print("  隐藏  %-60s %10s  %s" % (item["path"], format_bytes(item["size"]), item["reason_text"]))
    if data["counts"]["hidden"] == 0:
        print("没有发现隐藏媒体。")
    return 0


def cli_export(args):
    outdir = _expand(args.out)
    error = write_preflight(outdir)
    if error:
        print("导出目录不可写：%s（%s）" % (outdir, error), file=sys.stderr)
        return 2
    with open_source(args.export) as source:
        volume = read_volume(source)
        volume["_source"] = source
        hidden, visible = classify(volume)
        selected = hidden if not args.visible else hidden + visible
        if args.max:
            selected = selected[:args.max]
        if not selected:
            print("没有可导出的媒体文件。")
            return 1
        print("导出 %d 个文件到 %s" % (len(selected), outdir))

        def on_progress(index, count, name, done, size_of):
            percent = (index + done / float(size_of or 1)) * 100.0 / count
            sys.stdout.write("\r  %5.1f%%  %s" % (percent, name[:60]))
            sys.stdout.flush()

        export_items(source, volume, selected, outdir, on_progress, None, not args.no_probe)
        sys.stdout.write("\n")
        ok = failed = 0
        for entry in selected:
            if entry.error:
                failed += 1
                print("失败  %s：%s" % (entry.name, entry.error))
                continue
            ok += 1
            probed = entry.probe or {}
            extra = ""
            if probed.get("plaintext") is True:
                extra = "  明文可播"
            elif probed.get("plaintext") is False:
                extra = "  结构异常"
            print("完成  %s  %s  md5=%s%s" % (entry.dest, format_bytes(entry.bytes), entry.md5, extra))
        print("成功 %d，失败 %d" % (ok, failed))
        return 0 if failed == 0 else 1


def main(argv=None):
    parser = argparse.ArgumentParser(
        prog="hidden-media-export",
        description="导出光盘或 ISO 镜像中被 ISO 9660 / Joliet 手法隐藏的视频。",
    )
    parser.add_argument("--version", action="version", version="%(prog)s " + VERSION)
    parser.add_argument("--gui", action="store_true", help="启动浏览器界面（默认）")
    parser.add_argument("--port", type=int, default=0, help="GUI 监听端口，0 表示随机")
    parser.add_argument("--no-browser", action="store_true", help="GUI 启动时不自动打开浏览器")
    parser.add_argument("--scan", metavar="TARGET", help="只扫描，不导出")
    parser.add_argument("--export", metavar="TARGET", help="导出隐藏媒体")
    parser.add_argument("-o", "--out", default="", help="导出目录，默认 ~/Videos/隐藏视频导出")
    parser.add_argument("--max", type=int, default=0, help="最多导出几个文件")
    parser.add_argument("--visible", action="store_true", help="连正常可见的媒体一起导出")
    parser.add_argument("--no-probe", action="store_true", help="跳过 MP4 明文校验")
    parser.add_argument("--json", action="store_true", help="扫描结果输出 JSON")

    args = parser.parse_args(argv)

    try:
        if args.scan:
            return cli_scan(args)
        if args.export:
            return cli_export(args)
        return run_gui(args.port, not args.no_browser) or 0
    except SourceError as error:
        print("错误：%s" % error, file=sys.stderr)
        return 2
    except OSError as error:
        print("错误：%s" % (error.strerror or error), file=sys.stderr)
        return 2
    except KeyboardInterrupt:
        return 130


if __name__ == "__main__":
    sys.exit(main())
