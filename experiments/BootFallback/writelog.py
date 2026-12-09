#!/usr/bin/env python3
"""N4/F3: zeichnet mit QEMU blklogwrites auf, welche Sektoren das Vorschaltprogramm bei einer Probe in welcher Reihenfolge schreibt.

Aufruf: writelog.py <kit> <work mit base/base.img> <efi>...   Die Lage von FAT und Daten gilt fuer die 512-MiB-ESP des Installers.
"""
import argparse, struct, subprocess, sys
from pathlib import Path
import runs

RESERVED, SECTORS_PER_FAT, ESP = 32, 1023, 2048
DATA = RESERVED + 2 * SECTORS_PER_FAT


def record(a, efi):
    work, disk = runs.new(a, "writelog-" + efi, efi, runs.state(trial="b", tries=3))
    log = (work / "log").resolve(); log.touch(); real = subprocess.Popen

    def popen(arguments, **options):
        logged = (f"driver=blklogwrites,file.driver=raw,file.file.driver=file,file.file.filename={disk.path.resolve()},"
                  f"log.driver=file,log.filename={log},if=none,id=d")
        return real([logged if x.startswith(f"file={disk.path}") else x for x in arguments], **options)
    subprocess.Popen = popen
    try: guest = runs.Guest(disk, work)
    finally: subprocess.Popen = real
    guest.wait("gestellt", 60); guest.kill()
    return log.read_bytes()


def show(data):
    position, number = 512, 0  # der Kopf wird erst beim Leeren geschrieben und ist hier noch 0
    while position + 32 <= len(data):
        sector, count, _, _ = struct.unpack_from("<QQQQ", data, position); body = data[position + 512:position + 512 * (1 + count)]
        position += 512 * (1 + count); number += 1; r = sector - ESP
        where = (f"Cluster {(r - DATA) // 8 + 2}" if r >= DATA else "FAT2" if r >= RESERVED + SECTORS_PER_FAT else "FAT1" if r >= RESERVED else f"Reserve {r}")
        names = [body[k:k + 11].decode("latin1") for k in range(0, len(body), 32) if body[k + 11] == 32]
        kind = "Zustandsdatei" if body.startswith(b"zehos-slots") else "limine.conf" if body.startswith(b"timeout") else str(names) if where[0] == "C" else ""
        print(f"{number:3} {where}, {count} Sektor(en) {kind}")


if __name__ == "__main__":
    a = argparse.Namespace(kit=Path(sys.argv[1]), work=Path(sys.argv[2]), base=Path(sys.argv[2]) / "base/base.img")
    for name in sys.argv[3:]: print(name); show(record(a, name))
