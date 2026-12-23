"""ianitor_unformat.py - the worker behind Ianitor's "Recover formatted disk" window (decisions 808A-819A, 3 Dec 2026).

It imports RecuperaBit (engine/recuperabit, GPL-3.0-or-later, unchanged upstream source) and calls it directly (809A):
the window gets progress, the partitions and the folder tree as data, and exactly the ticked files are restored.
Because it imports GPL-3 code, this file is GPL-3.0-or-later too (the rest of Ianitor stays MIT).

Runs on the stick's embeddable Python 3.13 (PEroxide engine). Its python313._pth ignores PYTHONPATH and the script's
folder, so the engine folder is put on sys.path below. Start it with -I.

Changed in Generalmajor (23 Dec 2026; Ianitor's own copy does not have this): a restored file with blocks that could not
be read is named as damaged; probe knows disks whose sectors are not 512 bytes (--sector, or a GPT found at 4096), and
says the size it went by.

Commands (every command writes JSON lines on stdout, and --status <file> is rewritten atomically about twice a second;
a --stop <file> that appears stops a scan or a restore):

  probe   <source> [--size N] [--sector N]
          the partition table (MBR or GPT, or none) and the file system in each partition (NTFS, FAT32, exFAT ...)
  scan    <source> --state <file> --tree <file> [--size N] [--resume]
          reads every sector, feeds the engine, saves its own state to --state as it goes (819A: continue after a
          restart with --resume), then rebuilds the partitions and writes the tree (tab-separated, UTF-8) to --tree
  tree    <source> --state <file> --tree <file> [--size N]
          the tree again from a finished state file (no reading of the whole disk)
  restore <source> --state <file> --select <file> --out <folder> [--size N] [--report <file>]
          restores the files listed in --select (lines "<partition key><TAB><file id>"), under their folders; files the
          engine cannot restore (NTFS-compressed, damaged record) are NOT written (no 0-byte placeholder) and are named
          in the result and the report (816A)

<source> is an image file (raw .img/.dd, fixed .vhd) or a disk (\\\\.\\PhysicalDriveN; then --size is needed). It is
only ever opened for reading.

Tree file lines (tab-separated):
  P  key  label  offset_sectors  size_bytes  recoverable(0/1)  files  bytes
  N  key  id  parent  d|f  size  mtime  kind  flags  hint  name
  key = the partition's offset in sectors (the engine's own key); id = the engine's node id; parent '' = top level.
  kind = pictures | documents | video | other ('' for folders); flags: L = a lost folder (its name was lost),
  D = deleted before the format, G = only the name is known (no data).
"""
import json
import logging
import os
import pickle
import re
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))


def _find_engine(explicit=None):
    cands = []
    if explicit:
        cands.append(explicit)
    cands += [os.path.join(HERE, "engine"), os.path.join(HERE, "src", "src"), os.path.join(HERE, "src"),
              os.path.join(HERE, "..", "recuperabit", "engine")]
    for c in cands:
        if os.path.isdir(os.path.join(c, "recuperabit")):
            return os.path.abspath(c)
    return None


def _arg(name, default=None):
    if name in sys.argv:
        i = sys.argv.index(name)
        if i + 1 < len(sys.argv):
            return sys.argv[i + 1]
    return default


_eng = _find_engine(_arg("--engine"))
if _eng and _eng not in sys.path:
    sys.path.insert(0, _eng)

STATE_VERSION = 1
ALIGN = 4096            # every read of the source is a whole number of 4 KB blocks (raw disks need whole sectors)
CHUNK = 4 << 20         # the scan reads 4 MB at a time
SECTOR = 512            # the engine counts in 512-byte sectors
SAVE_EVERY = 15.0       # seconds between state saves during a scan
STATUS_EVERY = 0.4

PICTURES = set("jpg jpeg jpe png gif bmp tif tiff heic heif webp raw cr2 cr3 nef arw dng orf rw2 psd svg ico jfif".split())
DOCUMENTS = set(("doc docx docm dot dotx xls xlsx xlsm xlt ppt pptx pps ppsx odt ods odp odg pdf txt rtf csv md xml "
                 "html htm msg eml pst ost one pub vsd vsdx wpd wps tex epub mobi djvu xps oxps pages numbers key "
                 "json ini log").split())
VIDEO = set("mp4 m4v mov avi mkv wmv mpg mpeg mpe 3gp 3g2 webm mts m2ts ts vob flv f4v ogv dv asf rm rmvb".split())


def kind_of(name):
    ext = os.path.splitext(name)[1].lower().lstrip(".")
    if ext in PICTURES:
        return "pictures"
    if ext in DOCUMENTS:
        return "documents"
    if ext in VIDEO:
        return "video"
    return "other"


# ---------------------------------------------------------------------------
# Output: JSON lines + an atomic status file
# ---------------------------------------------------------------------------

class Out:
    def __init__(self, status_path=None, stop_path=None):
        self.status_path = status_path
        self.stop_path = stop_path
        self.st = {"state": "running", "phase": "", "done": 0, "total": 0, "pct": 0, "eta_s": None, "rate": 0,
                   "message": "", "result": None, "updated": ""}
        self.last = 0.0

    def line(self, obj):
        try:
            sys.stdout.write(json.dumps(obj, ensure_ascii=True) + "\n")
            sys.stdout.flush()
        except Exception:  # pylint: disable=W0703 - no console (pythonw), or a closed pipe: the status file still works
            pass

    def status(self, force=False, **kw):
        self.st.update(kw)
        now = time.time()
        if not force and now - self.last < STATUS_EVERY:
            return
        self.last = now
        self.st["updated"] = time.strftime("%Y-%m-%dT%H:%M:%S")
        self.line(dict(self.st, event="status"))
        if self.status_path:
            tmp = self.status_path + ".tmp"
            # the window may have the status file open just then (os.replace fails on Windows); a lost progress write is
            # fine, but a lost forced write (phase change, "done") left the window at "running" for ever (5 Dec 2026),
            # so forced writes try again for about 3 seconds
            tries = 30 if force else 1
            for i in range(tries):
                try:
                    with open(tmp, "w", encoding="utf-8") as f:
                        json.dump(self.st, f, ensure_ascii=True)
                    os.replace(tmp, self.status_path)
                    break
                except OSError:
                    if i + 1 < tries:
                        time.sleep(0.1)

    def stop_wanted(self):
        return bool(self.stop_path) and os.path.exists(self.stop_path)

    def finish(self, state, message, result=None):
        self.status(force=True, state=state, message=message, result=result, pct=100 if state == "done" else self.st["pct"])


# ---------------------------------------------------------------------------
# The source, read in whole blocks (a raw disk refuses reads that are not whole sectors, and its end must be known)
# ---------------------------------------------------------------------------

class AlignedSource:
    """A read-only file-like object over an image or a raw disk: every real read is whole 4 KB blocks, a block that
    cannot be read becomes zeros (and is counted), and nothing past the known size is read."""

    def __init__(self, path, size=None):
        self.path = path
        self.raw = open(path, "rb", buffering=0)
        if size is None:
            try:
                size = os.path.getsize(path)
            except OSError:
                size = 0
            if not size:
                try:
                    size = self.raw.seek(0, 2)
                except OSError:
                    size = 0
        if not size:
            raise ValueError("The size of %s is not known: pass --size" % path)
        self.size = int(size)
        self.pos = 0
        self.bad_blocks = 0

    def seek(self, offset, whence=0):
        if whence == 0:
            self.pos = int(offset)
        elif whence == 1:
            self.pos += int(offset)
        else:
            self.pos = self.size + int(offset)
        if self.pos < 0:
            self.pos = 0
        return self.pos

    def tell(self):
        return self.pos

    def _read_blocks(self, start, end):
        try:
            self.raw.seek(start)
            data = self.raw.read(end - start)
            if data is not None and len(data) == end - start:
                return data
        except OSError:
            data = None
        # one block at a time; a block that cannot be read is zeros
        parts = []
        b = start
        while b < end:
            n = min(ALIGN, end - b)
            try:
                self.raw.seek(b)
                piece = self.raw.read(n)
                if piece is None or len(piece) < n:
                    piece = (piece or b"") + b"\x00" * (n - len(piece or b""))
                    self.bad_blocks += 1
            except OSError:
                piece = b"\x00" * n
                self.bad_blocks += 1
            parts.append(piece)
            b += n
        return b"".join(parts)

    def read(self, n=-1):
        if self.pos >= self.size:
            return b""
        if n is None or n < 0:
            n = self.size - self.pos
        n = min(n, self.size - self.pos)
        if n <= 0:
            return b""
        start = (self.pos // ALIGN) * ALIGN
        end = -(-(self.pos + n) // ALIGN) * ALIGN
        end = min(end, self.size)
        data = self._read_blocks(start, end)
        out = data[self.pos - start:self.pos - start + n]
        self.pos += len(out)
        return out

    def close(self):
        try:
            self.raw.close()
        except OSError:
            pass


# ---------------------------------------------------------------------------
# probe: partition table and file systems
# ---------------------------------------------------------------------------

def fs_name(boot):
    if len(boot) < 512:
        return ""
    if boot[3:11] == b"NTFS    ":
        return "NTFS"
    if boot[3:11] == b"EXFAT   ":
        return "exFAT"
    if boot[3:7] == b"ReFS":
        return "ReFS"
    if boot[3:11] == b"-FVE-FS-":
        return "BitLocker"
    if boot[82:90] == b"FAT32   ":
        return "FAT32"
    if boot[54:59] in (b"FAT12", b"FAT16") or boot[54:57] == b"FAT":
        return "FAT"
    return ""


def fs_name_deep(src, off):
    """The boot-sector name, else a few signatures further in (ext, HFS+/APFS, Linux swap); '' when nothing."""
    src.seek(off)
    head = src.read(4096 + 1024 + 2048)
    name = fs_name(head[:512])
    if name:
        return name
    if len(head) >= 1024 + 0x3A and head[1024 + 0x38:1024 + 0x3A] == b"\x53\xef":
        return "ext2/3/4 (Linux)"
    if len(head) >= 1026 and head[1024:1026] in (b"H+", b"HX"):
        return "HFS+ (Mac)"
    if len(head) >= 36 and head[32:36] == b"NXSB":
        return "APFS (Mac)"
    if len(head) >= 4096 and head[4086:4096] in (b"SWAPSPACE2", b"SWAP-SPACE"):
        return "Linux swap"
    if not head.strip(b"\x00"):
        return "empty"
    return ""


GPT_NAMES = {
    "C12A7328-F81F-11D2-BA4B-00A0C93EC93B": "EFI system",
    "E3C9E316-0B5C-4DB8-817D-F92DF00215AE": "Microsoft reserved",
    "EBD0A0A2-B9E5-4433-87C0-68B6B72699C7": "Windows data",
    "DE94BBA4-06D1-4D40-A16A-BFD50179D6AC": "Windows recovery",
}


def _guid(b):
    d1 = int.from_bytes(b[0:4], "little")
    d2 = int.from_bytes(b[4:6], "little")
    d3 = int.from_bytes(b[6:8], "little")
    return "%08X-%04X-%04X-%s-%s" % (d1, d2, d3, b[8:10].hex().upper(), b[10:16].hex().upper())


def probe(src, sector=SECTOR):
    src.seek(0)
    mbr = src.read(512)
    parts = []
    table = "none"
    if len(mbr) == 512 and mbr[510:512] == b"\x55\xaa":
        entries = [mbr[446 + 16 * i:462 + 16 * i] for i in range(4)]
        types = [e[4] for e in entries]
        if 0xEE in types:
            table = "GPT"
            src.seek(sector)
            hdr = src.read(512)
            if hdr[0:8] != b"EFI PART" and sector == SECTOR:
                # an image does not say what sectors its disk had
                src.seek(4096)
                hdr = src.read(512)
                if hdr[0:8] == b"EFI PART":
                    sector = 4096
            if hdr[0:8] == b"EFI PART":
                lba = int.from_bytes(hdr[72:80], "little")
                count = min(int.from_bytes(hdr[80:84], "little"), 256)
                esize = int.from_bytes(hdr[84:88], "little") or 128
                src.seek(lba * sector)
                raw = src.read(count * esize)
                for i in range(count):
                    e = raw[i * esize:(i + 1) * esize]
                    if len(e) < 56 or not e[0:16].strip(b"\x00"):
                        continue
                    first = int.from_bytes(e[32:40], "little")
                    last = int.from_bytes(e[40:48], "little")
                    t = _guid(e[0:16])
                    name = e[56:128].decode("utf-16-le", "replace").split("\x00")[0]
                    parts.append({"number": i + 1, "offset": first * sector, "size": (last - first + 1) * sector,
                                  "type": GPT_NAMES.get(t, t), "name": name})
        elif fs_name(mbr) == "":
            table = "MBR"
            for i, e in enumerate(entries):
                if e[4] == 0:
                    continue
                start = int.from_bytes(e[8:12], "little")
                count = int.from_bytes(e[12:16], "little")
                if e[4] in (0x05, 0x0F, 0x85):
                    # extended: the logical partitions follow in a chain of EBRs (numbered 5, 6, ... as PhotoRec does)
                    n = 5
                    ebr = start
                    seen = set()
                    while ebr and ebr not in seen and len(seen) < 64:
                        seen.add(ebr)
                        src.seek(ebr * sector)
                        b = src.read(512)
                        if len(b) < 512 or b[510:512] != b"\x55\xaa":
                            break
                        l1, l2 = b[446:462], b[462:478]
                        if l1[4]:
                            ls = ebr + int.from_bytes(l1[8:12], "little")
                            parts.append({"number": n, "offset": ls * sector,
                                          "size": int.from_bytes(l1[12:16], "little") * sector,
                                          "type": "0x%02X" % l1[4], "name": ""})
                            n += 1
                        nxt = int.from_bytes(l2[8:12], "little")
                        ebr = start + nxt if l2[4] and nxt else 0
                    continue
                parts.append({"number": i + 1, "offset": start * sector, "size": count * sector,
                              "type": "0x%02X" % e[4], "name": ""})
    if table == "none" or (table == "MBR" and not parts and fs_name(mbr)):
        # no partition table: a file system across the whole disk (a "superfloppy" stick or card)
        name = fs_name_deep(src, 0)
        table = "none"
        parts = [{"number": 1, "offset": 0, "size": src.size, "type": "whole disk", "name": ""}] if name != "empty" else []
    for p in parts:
        p["fs"] = fs_name_deep(src, p["offset"]) if p["offset"] + 4096 <= src.size else ""
    return {"table": table, "size": src.size, "sector": sector, "partitions": parts, "bad_blocks": src.bad_blocks}


# ---------------------------------------------------------------------------
# scan: feed the engine, save state as it goes
# ---------------------------------------------------------------------------

_MARK = re.compile(rb"FILE|BAAD|INDX|NTFS")


def _feed_chunk(scanner, chunk, first_sector):
    """Feed the engine only the sectors that can interest it: its feed() looks for FILE/BAAD/INDX at the start of a
    sector and NTFS in its first 8 bytes. Every other sector would return None, so it is skipped (same result,
    far fewer Python calls)."""
    hits = set()
    for m in _MARK.finditer(chunk):
        k = m.start()
        r = k % SECTOR
        if (r == 0) or (m.group() == b"NTFS" and r <= 4):
            hits.add(k // SECTOR)
    for s in sorted(hits):
        sector = chunk[s * SECTOR:(s + 1) * SECTOR]
        if len(sector) == SECTOR:
            scanner.feed(first_sector + s, sector)


def save_state(path, st):
    tmp = path + ".tmp"
    with open(tmp, "wb") as f:
        pickle.dump(st, f, protocol=4)
    os.replace(tmp, path)
    # a small JSON beside it, so the window can say "stopped at 42 %" without reading the pickle
    side = {k: st[k] for k in ("source", "size", "next_sector", "done", "started", "elapsed", "saved", "bad_blocks")}
    side["total"] = int(st["size"]) // SECTOR
    side["pct"] = round(100.0 * int(st["next_sector"]) / max(1, side["total"]), 1)
    try:
        with open(path + ".json.tmp", "w", encoding="utf-8") as f:
            json.dump(side, f, ensure_ascii=True)
        os.replace(path + ".json.tmp", path + ".json")
    except OSError:
        pass


def load_state(path):
    with open(path, "rb") as f:
        st = pickle.load(f)
    if not isinstance(st, dict) or st.get("version") != STATE_VERSION:
        raise ValueError("The save file is from another version of this tool.")
    return st


def new_scanner(src, st=None):
    from recuperabit.fs.ntfs import NTFSScanner
    sc = NTFSScanner(src)
    if st:
        # sorted, so a resumed scan and a tree or restore run see the same order (the engine's sets keep it)
        for i in sorted(st["found_file"]):
            sc.found_file.add(i)
        for i in sorted(st["found_indx"]):
            sc.found_indx.add(i)
        sc.found_boot = sorted(st["found_boot"])
    return sc


def scanner_state(sc, src, next_sector, done, started, elapsed):
    return {"version": STATE_VERSION, "source": src.path, "size": src.size, "next_sector": next_sector,
            "done": done, "found_file": sorted(sc.found_file), "found_indx": sorted(sc.found_indx),
            "found_boot": list(sc.found_boot), "started": started, "elapsed": elapsed, "bad_blocks": src.bad_blocks,
            "saved": time.strftime("%Y-%m-%d %H:%M:%S")}


def cmd_scan(src, out, state_path, tree_path, resume):
    total = src.size // SECTOR
    st = None
    if resume and state_path and os.path.exists(state_path):
        st = load_state(state_path)
        if int(st["size"]) != src.size:
            raise ValueError("The save file belongs to a disk of another size.")
    sc = new_scanner(src, st)
    start_sector = int(st["next_sector"]) if st else 0
    started = st["started"] if st else time.strftime("%Y-%m-%d %H:%M:%S")
    before = float(st["elapsed"]) if st else 0.0
    if st:
        src.bad_blocks = int(st.get("bad_blocks", 0))
    if st and st.get("done"):
        out.status(force=True, phase="scan", done=total, total=total, pct=100, message="Scan already finished")
    else:
        t0 = time.time()
        last_save = t0
        sector = start_sector
        rate = 0.0
        out.status(force=True, phase="scan", done=sector, total=total,
                   message=("Going on from %.1f %%" % (100.0 * sector / total)) if sector else "Reading the disk")
        while sector < total:
            src.seek(sector * SECTOR)
            chunk = src.read(min(CHUNK, (total - sector) * SECTOR))
            if not chunk:
                break
            _feed_chunk(sc, chunk, sector)
            sector += len(chunk) // SECTOR
            now = time.time()
            run = now - t0
            if run > 0.5:
                rate = (sector - start_sector) / run
            eta = (total - sector) / rate if rate > 0 else None
            out.status(phase="scan", done=sector, total=total, pct=int(100.0 * sector / total), rate=int(rate * SECTOR),
                       eta_s=int(eta) if eta is not None else None, bad_blocks=src.bad_blocks,
                       message="%d of %d MB read" % (sector * SECTOR >> 20, total * SECTOR >> 20))
            if state_path and now - last_save >= SAVE_EVERY:
                save_state(state_path, scanner_state(sc, src, sector, False, started, before + run))
                last_save = now
            if out.stop_wanted():
                if state_path:
                    save_state(state_path, scanner_state(sc, src, sector, False, started, before + run))
                out.finish("stopped", "Stopped at %.1f %%. The scan so far is saved; it can go on from there." %
                           (100.0 * sector / total), {"next_sector": sector, "total": total})
                return
        elapsed = before + (time.time() - t0)
        if state_path:
            save_state(state_path, scanner_state(sc, src, total, True, started, elapsed))
    # the tree from the saved state, the same way a later restore will build it
    if state_path:
        sc = new_scanner(src, load_state(state_path))
    res = write_tree(sc, src, out, tree_path)
    st2 = load_state(state_path) if state_path else {}
    res["seconds"] = round(float(st2.get("elapsed", 0)), 1)
    res["bad_blocks"] = src.bad_blocks
    n_files = res["files"]
    n_parts = len(res["partitions"])
    out.finish("done", "Scan finished: %d file%s in %d partition%s" % (
        n_files, "" if n_files == 1 else "s", n_parts, "" if n_parts == 1 else "s"), res)


# ---------------------------------------------------------------------------
# partitions and the tree
# ---------------------------------------------------------------------------

def get_parts(sc, out=None):
    """The engine's partitions, rebuilt (root id 5, LostFiles -1). Engine log lines go to a quiet logger."""
    if out:
        out.status(force=True, phase="rebuild", message="Rebuilding the folders")
    parts = sc.get_partitions()
    for p in parts.values():
        p.rebuild()
    return parts


def _hidden(node):
    """NTFS's own files (records 0-23 except the root), streams (they are attached to their file) and the volume's
    System Volume Information are not shown."""
    idx = node.index
    if isinstance(idx, str):
        return True
    if 0 <= idx < 24 and idx != 5:
        return True
    try:
        if node.ignore():
            return True
    except Exception:  # pylint: disable=W0703
        return True
    return False


def _clean(text):
    return str(text).replace("\t", " ").replace("\r", " ").replace("\n", " ")


def _mtime(node):
    try:
        m = node.get_mac()[0]
        if m is not None:
            return m.astimezone().strftime("%Y-%m-%d %H:%M")
    except Exception:  # pylint: disable=W0703
        pass
    return ""


def _hint(counts, nfiles):
    if not nfiles:
        return "empty"
    top = sorted(counts.items(), key=lambda kv: (-kv[1], kv[0]))
    if len(top) == 1:
        ext, n = top[0]
        return "%d %s file%s" % (n, ext or "no-extension", "" if n == 1 else "s")
    bits = ", ".join("%d %s" % (n, ext or "other") for ext, n in top[:3])
    return "%d files: %s%s" % (nfiles, bits, " ..." if len(top) > 3 else "")


LOOSE_NAME = "Files without a folder"


def lost_names(part):
    """Ghost folders under LostFiles (the engine's Dir_NN) -> 'Lost folder 1, 2 ...' in the order of their ids."""
    ghosts = sorted((c for c in part.lost.children if c.is_directory and c.is_ghost and not _hidden(c)),
                    key=lambda c: (not isinstance(c.index, int), c.index if isinstance(c.index, int) else 0))
    return {c.index: "Lost folder %d" % (i + 1) for i, c in enumerate(ghosts)}


def walk_part(part):
    """Yield (node, parent_id_for_tree, display_name, is_lost_group) for every shown node, parents before children.
    parent '' = top level. Files that hang directly under LostFiles go into one group, LOOSE_NAME (id -1)."""
    names = lost_names(part)
    seen = set()
    stack = []
    if part.root is not None:
        for c in part.root.children:
            stack.append((c, ""))
    loose = []
    for c in part.lost.children:
        if c.index in names:
            stack.append((c, ""))
        elif not _hidden(c):
            loose.append(c)
    order = []
    while stack:
        node, parent = stack.pop()
        if id(node) in seen or _hidden(node):
            continue
        if parent == "" and node.name.lower() == "system volume information":
            continue   # the volume's own folder (the new, empty one after a format has it too)
        seen.add(id(node))
        lost = node.index in names
        order.append((node, parent, names.get(node.index, node.name), lost))
        if node.is_directory or node.children:
            for c in node.children:
                stack.append((c, str(node.index)))
    if loose:
        order.append((part.lost, "", LOOSE_NAME, True))
        for c in loose:
            if id(c) in seen:
                continue
            seen.add(id(c))
            order.append((c, str(part.lost.index), c.name, False))
            if c.is_directory or c.children:
                st = [(g, str(c.index)) for g in c.children]
                while st:
                    node, parent = st.pop()
                    if id(node) in seen or _hidden(node):
                        continue
                    seen.add(id(node))
                    order.append((node, parent, node.name, False))
                    for g in node.children:
                        st.append((g, str(node.index)))
    return order


def write_tree(sc, src, out, tree_path):
    parts = get_parts(sc, out)
    out.status(force=True, phase="tree", message="Writing the list of files")
    lines = []
    summary = []
    keys = sorted(parts, key=lambda k: -len(parts[k].files))
    for key in keys:
        part = parts[key]
        order = walk_part(part)
        files = [n for n, _, _, _ in order if not (n.is_directory or n.children)]
        if not files:
            continue
        nbytes = sum(int(n.size or 0) for n in files)
        # folder hints (815A): what is inside each lost folder
        hints = {}
        for node, _, _, lost in order:
            if lost:
                counts = {}
                nf = 0
                st = list(node.children)
                seen = set()
                while st:
                    c = st.pop()
                    if id(c) in seen or _hidden(c):
                        continue
                    seen.add(id(c))
                    if c.is_directory or c.children:
                        st.extend(c.children)
                    else:
                        nf += 1
                        ext = os.path.splitext(c.name)[1].lower()
                        counts[ext] = counts.get(ext, 0) + 1
                hints[id(node)] = _hint(counts, nf)
        size_b = int(part.size * SECTOR) if part.size else ""
        # the key is where the engine found the file table; part.offset is where the partition starts (when it knows)
        start = int(part.offset) if part.offset is not None else int(key)
        label = "NTFS at %d MB" % ((start * SECTOR) >> 20)
        lines.append("\t".join(["P", str(key), label, str(start), str(size_b), "1" if part.recoverable else "0",
                                str(len(files)), str(nbytes)]))
        for node, parent, name, lost in order:
            isdir = node.is_directory or bool(node.children) or lost
            flags = ""
            if lost:
                flags += "L"
            if node.is_deleted:
                flags += "D"
            if node.is_ghost and not isdir:
                flags += "G"
            lines.append("\t".join(["N", str(key), str(node.index), parent, "d" if isdir else "f",
                                    "" if isdir else str(int(node.size or 0)), _mtime(node),
                                    "" if isdir else kind_of(name), flags, hints.get(id(node), ""), _clean(name)]))
        summary.append({"key": key, "label": label, "files": len(files), "bytes": nbytes,
                        "recoverable": bool(part.recoverable), "offset_bytes": start * SECTOR})
    if tree_path:
        tmp = tree_path + ".tmp"
        with open(tmp, "w", encoding="utf-8", newline="\n") as f:
            f.write("\n".join(lines) + "\n")
        os.replace(tmp, tree_path)
    return {"partitions": summary, "files": sum(p["files"] for p in summary), "tree": tree_path}


# ---------------------------------------------------------------------------
# restore exactly the ticked files
# ---------------------------------------------------------------------------

_BAD_CHARS = re.compile(r'[<>:"/\\|?*\x00-\x1f]')
_RESERVED = set(["CON", "PRN", "AUX", "NUL"] + ["COM%d" % i for i in range(1, 10)] + ["LPT%d" % i for i in range(1, 10)])


def safe_name(name):
    n = _BAD_CHARS.sub("_", name).rstrip(" .")
    if not n:
        n = "_"
    if n.split(".")[0].upper() in _RESERVED:
        n = "_" + n
    return n[:240]


def long_path(p):
    p = os.path.abspath(p)
    if os.name == "nt" and not p.startswith("\\\\?\\"):
        if p.startswith("\\\\"):
            return "\\\\?\\UNC\\" + p[2:]
        return "\\\\?\\" + p
    return p


class _Catch(logging.Handler):
    def __init__(self):
        logging.Handler.__init__(self, logging.WARNING)
        self.msgs = []

    def emit(self, record):
        try:
            self.msgs.append((record.levelno, record.getMessage()))
        except Exception:  # pylint: disable=W0703
            pass


def why_not(msgs):
    text = " ".join(m for _, m in msgs)
    if "compressed" in text:
        return "NTFS-compressed (Ianitor cannot unpack these files yet)"
    if "ghost" in text:
        return "only its name was found, not its data"
    if "Invalid MFT entry" in text:
        return "its file record is damaged"
    if "missing runlist" in text or "non-resident" in text:
        return "where its data lies is not known"
    if "$DATA" in text:
        return "no data found for it"
    return "the scan could not read it"


def node_path(part, node, names):
    """The folders above a node, as shown in the tree (lost folders by their new names), root first."""
    out = []
    cur = node
    guard = 0
    while cur is not None and guard < 1024:
        guard += 1
        if cur.index == part.root_id:
            break
        if cur.index == part.lost.index:
            out.append(LOOSE_NAME)
            break
        if cur.index in names:
            out.append(names[cur.index])
            break
        out.append(safe_name(cur.name))
        cur = part.get(cur.parent) if cur.parent is not None else None
    out.reverse()
    return out


def parse_id(text):
    try:
        return int(text)
    except ValueError:
        return text


def cmd_restore(src, out, state_path, select_path, out_dir, report_path):
    st = load_state(state_path)
    if not st.get("done"):
        raise ValueError("The scan has not finished: let it finish (or go on with it) before restoring.")
    sc = new_scanner(src, st)
    want = {}
    with open(select_path, encoding="utf-8") as f:
        for ln in f:
            ln = ln.rstrip("\r\n")
            if not ln or ln.startswith("#"):
                continue
            k, _, i = ln.partition("\t")
            want.setdefault(int(k), []).append(parse_id(i))
    parts = get_parts(sc, out)
    multi = len([k for k in want if k in parts]) > 1
    jobs = []
    for key, ids in want.items():
        part = parts.get(key)
        if part is None:
            continue
        names = lost_names(part)
        start = int(part.offset) if part.offset is not None else key
        top = ["NTFS at %d MB" % ((start * SECTOR) >> 20)] if multi else []
        for i in ids:
            node = part.get(i)
            if node is None or node.is_directory:
                continue
            rel = top + node_path(part, node, names)
            jobs.append((part, node, rel))
    total = sum(int(n.size or 0) for _, n, _ in jobs)
    done_b = 0
    restored, failed, damaged = [], [], []
    written = set()
    catch = _Catch()
    root_log = logging.getLogger()
    root_log.addHandler(catch)
    t0 = time.time()
    os.makedirs(long_path(out_dir), exist_ok=True)
    stopped = False
    for n_job, (part, node, rel) in enumerate(jobs):
        if out.stop_wanted():
            stopped = True
            break
        shown = "\\".join(rel)
        catch.msgs = []
        unread = src.bad_blocks
        try:
            content = node.get_content(part)
        except Exception as exc:  # pylint: disable=W0703
            catch.msgs.append((logging.ERROR, "error: %s" % exc))
            content = None
        if content is None:
            # 816A: no 0-byte placeholder; the file is named instead
            failed.append({"path": shown, "size": int(node.size or 0), "why": why_not(catch.msgs)})
            done_b += int(node.size or 0)
            continue
        target = os.path.join(out_dir, *rel)
        base, ext = os.path.splitext(target)
        k = 2
        while target.lower() in written:
            target = "%s (%d)%s" % (base, k, ext)
            k += 1
        written.add(target.lower())
        nbytes = 0
        try:
            os.makedirs(long_path(os.path.dirname(target)), exist_ok=True)
            with open(long_path(target), "wb") as f:
                if isinstance(content, (bytes, bytearray)):
                    f.write(content)
                    nbytes = len(content)
                else:
                    for piece in content:
                        f.write(piece)
                        nbytes += len(piece)
                        out.status(phase="restore", done=done_b + nbytes, total=total,
                                   pct=int(100.0 * (done_b + nbytes) / total) if total else 0,
                                   message="%d of %d files: %s" % (n_job + 1, len(jobs), shown))
                        if out.stop_wanted():
                            break
        except OSError as exc:
            failed.append({"path": shown, "size": int(node.size or 0), "why": "could not be written: %s" % exc.strerror})
            done_b += int(node.size or 0)
            continue
        try:
            mtime, atime, _ = node.get_mac()
            if mtime is not None:
                a = time.mktime((atime or mtime).astimezone().timetuple())
                m = time.mktime(mtime.astimezone().timetuple())
                os.utime(long_path(target), (a, m))
        except (OSError, ValueError, OverflowError):
            pass
        problems = [m for lv, m in catch.msgs if "Failed to read" in m or "Missing part" in m or "overlap" in m]
        rec = {"path": os.path.relpath(target, out_dir), "size": nbytes}
        if problems or src.bad_blocks > unread or (node.size and nbytes != int(node.size)):
            rec["why"] = "parts could not be read and are zeros or missing"
            damaged.append(rec)
        restored.append(rec)
        done_b += int(node.size or 0)
        out.status(phase="restore", done=done_b, total=total, pct=int(100.0 * done_b / total) if total else 100,
                   message="%d of %d files: %s" % (n_job + 1, len(jobs), shown))
    root_log.removeHandler(catch)
    res = {"restored": len(restored), "bytes": sum(r["size"] for r in restored), "failed": failed, "damaged": damaged,
           "asked": len(jobs), "out": out_dir, "seconds": round(time.time() - t0, 1), "stopped": stopped,
           "bad_blocks": src.bad_blocks}
    if report_path:
        write_report(report_path, src, res)
        res["report"] = report_path
    msg = "%d of %d files restored" % (len(restored), len(jobs))
    if damaged:
        msg += "; %d may be damaged" % len(damaged)
    if failed:
        msg += "; %d could not be restored" % len(failed)
    if stopped:
        msg = "Stopped. " + msg
    out.finish("stopped" if stopped else "done", msg, res)


def write_report(path, src, res):
    lines = ["Ianitor - Salvage (recover formatted disk): restore report",
             "Saved: " + time.strftime("%Y-%m-%d %H:%M"),
             "Patient: " + src.path + "  (%d MB)" % (src.size >> 20),
             "Restored to: " + res["out"],
             "",
             "Restored: %d of %d files, %.1f MB, in %.0f s" % (res["restored"], res["asked"], res["bytes"] / 1048576.0,
                                                                res["seconds"])]
    if res.get("stopped"):
        lines.append("STOPPED before the end.")
    if res.get("bad_blocks"):
        lines.append("Unreadable 4 KB blocks on the patient: %d (read as zeros)." % res["bad_blocks"])
    lines.append("")
    if res["failed"]:
        lines.append("NOT RECOVERED (%d) - no file was written for these:" % len(res["failed"]))
        for f in res["failed"]:
            lines.append("  %s  (%d bytes): %s" % (f["path"], f["size"], f["why"]))
        lines.append("  Try PhotoRec for these: it finds files by their content, without names or folders.")
        lines.append("")
    if res["damaged"]:
        lines.append("RESTORED BUT MAY BE DAMAGED (%d):" % len(res["damaged"]))
        for f in res["damaged"]:
            lines.append("  %s: %s" % (f["path"], f["why"]))
        lines.append("")
    lines.append("Engine: RecuperaBit (GPL-3.0-or-later, https://github.com/Lazza/RecuperaBit), driven by Ianitor's own "
                 "worker. Folders whose names were lost are called 'Lost folder 1, 2 ...'.")
    with open(path, "w", encoding="utf-8-sig", newline="\r\n") as f:
        f.write("\n".join(lines) + "\n")


# ---------------------------------------------------------------------------

def main():
    log = _arg("--log")
    if log:
        logging.basicConfig(filename=log, encoding="utf-8", level=logging.WARNING,
                            format="%(asctime)s %(levelname)s:%(message)s")
    elif sys.stderr is not None:
        logging.basicConfig(stream=sys.stderr, level=logging.WARNING, format="%(levelname)s:%(message)s")
    else:
        logging.getLogger().addHandler(logging.NullHandler())
    if len(sys.argv) < 3 or sys.argv[1] not in ("probe", "scan", "tree", "restore"):
        sys.stderr.write(__doc__)
        return 2
    cmd, source = sys.argv[1], sys.argv[2]
    out = Out(_arg("--status"), _arg("--stop"))
    if not _eng and cmd != "probe":
        out.finish("failed", "A part of the recovery tool is missing from this stick. Make a new Ianitor stick, or copy the tool again.")
        return 1
    size = _arg("--size")
    src = None
    try:
        src = AlignedSource(source, int(size) if size else None)
        if cmd == "probe":
            res = probe(src, int(_arg("--sector") or SECTOR))
            out.line(dict(res, event="probe"))
            n_parts = len(res["partitions"])
            out.finish("done", "%d partition%s" % (n_parts, "" if n_parts == 1 else "s"), res)
        elif cmd == "scan":
            cmd_scan(src, out, _arg("--state"), _arg("--tree"), "--resume" in sys.argv)
        elif cmd == "tree":
            sc = new_scanner(src, load_state(_arg("--state")))
            res = write_tree(sc, src, out, _arg("--tree"))
            out.finish("done", "%d files" % res["files"], res)
        elif cmd == "restore":
            cmd_restore(src, out, _arg("--state"), _arg("--select"), _arg("--out"), _arg("--report"))
    except Exception as exc:  # pylint: disable=W0703
        out.finish("failed", "%s: %s" % (type(exc).__name__, exc))
        return 1
    finally:
        if src is not None:
            src.close()
    return 0


if __name__ == "__main__":
    sys.exit(main())
