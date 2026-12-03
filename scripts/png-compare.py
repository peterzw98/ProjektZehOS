#!/usr/bin/env python3
"""Vergleicht zwei PNG pixelweise (nur Standardbibliothek, Dekoder aus png-nonwhite.py).

Nutzung: png-compare.py <a.png> <b.png> [--toleranz 1] [--max-pixel 0]
Ausgabe: "<breite>x<hoehe> max-abweichung R=<r> G=<g> B=<b> abweichende-pixel <n>/<gesamt>"; ein Pixel weicht ab,
wenn ein Farbkanal um mehr als --toleranz differiert (Alpha wird ignoriert; Vorgabe 1 = hoechstens 1 je Kanal). Exit 0, wenn hoechstens --max-pixel Pixel
abweichen (Vorgabe 0), Exit 1 bei mehr Abweichungen oder unterschiedlicher Groesse, Exit 2 bei unlesbarer Datei.
"""
import argparse
import importlib.util
import struct
import sys
import zlib
from pathlib import Path


def _lade_dekoder():
    spec = importlib.util.spec_from_file_location("png_nonwhite", Path(__file__).with_name("png-nonwhite.py"))
    modul = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(modul)
    return modul


def dekodiere(path: Path):
    """Liefert (breite, hoehe, zeilen, bytes je Pixel, Farbkanaele); Graustufen zaehlen als ein Kanal."""
    nw = _lade_dekoder()
    data = path.read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("keine PNG-Signatur")
    pos, idat, header = 8, [], None
    while pos < len(data):
        length, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + length]
        if kind == b"IHDR":
            header = struct.unpack(">IIBBBBB", body)
        elif kind == b"IDAT":
            idat.append(body)
        elif kind == b"IEND":
            break
        pos += 12 + length
    if header is None:
        raise ValueError("IHDR fehlt")
    width, height, depth, color, _, _, interlace = header
    if depth != 8 or color not in nw.CHANNELS or interlace:
        raise ValueError(f"Format nicht unterstuetzt (Tiefe {depth}, Farbtyp {color}, Interlace {interlace})")
    bpp, used = nw.CHANNELS[color], nw.COLOR[color]
    raw = zlib.decompress(b"".join(idat))
    # Abgeschnittene Datenstroeme vor dem Entfiltern abfangen (sonst IndexError statt Exit 2).
    if len(raw) != height * (1 + width * bpp):
        raise ValueError(f"Bilddaten haben falsche Laenge ({len(raw)} statt {height * (1 + width * bpp)})")
    stride = 1 + width * bpp
    for y in range(height):
        if raw[y * stride] > 4:
            raise ValueError(f"unbekannter Filtertyp {raw[y * stride]} in Zeile {y}")
    return width, height, nw.unfilter(raw, width, height, bpp), bpp, used


def vergleiche(a: Path, b: Path, toleranz: int = 1):
    """Liefert (breite, hoehe, max je Kanal [r, g, b], abweichende Pixel, gesamt); None bei verschiedener Groesse."""
    wa, ha, ra, bppa, useda = dekodiere(a)
    wb, hb, rb, bppb, usedb = dekodiere(b)
    if (wa, ha) != (wb, hb):
        return None
    maxima, abweichend = [0, 0, 0], 0
    for za, zb in zip(ra, rb):
        for x in range(wa):
            pa = za[x * bppa:x * bppa + useda]
            pb = zb[x * bppb:x * bppb + usedb]
            # Graustufen gegen Farbe: den einen Kanal auf alle drei Kanaele abbilden.
            pa = pa * 3 if useda == 1 else pa
            pb = pb * 3 if usedb == 1 else pb
            if pa == pb:
                continue
            gross = False
            for k in range(3):
                d = abs(pa[k] - pb[k])
                if d > maxima[k]:
                    maxima[k] = d
                if d > toleranz:
                    gross = True
            if gross:
                abweichend += 1
    return wa, ha, maxima, abweichend, wa * ha


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("a", type=Path)
    parser.add_argument("b", type=Path)
    parser.add_argument("--toleranz", type=int, default=1)
    parser.add_argument("--max-pixel", type=int, default=0)
    args = parser.parse_args()
    try:
        ergebnis = vergleiche(args.a, args.b, args.toleranz)
    except (OSError, ValueError, zlib.error, struct.error) as error:
        print(f"PNG unlesbar: {error}")
        return 2
    if ergebnis is None:
        print("Groesse verschieden")
        return 1
    breite, hoehe, m, n, gesamt = ergebnis
    print(f"{breite}x{hoehe} max-abweichung R={m[0]} G={m[1]} B={m[2]} abweichende-pixel {n}/{gesamt}")
    return 0 if n <= args.max_pixel else 1


if __name__ == "__main__":
    sys.exit(main())
