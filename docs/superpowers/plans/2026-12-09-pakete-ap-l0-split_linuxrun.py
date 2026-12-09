#!/usr/bin/env python3
"""L0: zerlegt ProjektZeh/Runtime/CosmosLinuxRun.cs in partial-Dateien, ohne eine Zeile zu aendern.

Aufruf vom Repository-Stamm:  python3 docs/superpowers/plans/2026-12-09-pakete-ap-l0-split_linuxrun.py [--check]
--check schreibt nichts und prueft nur, ob die Datei dem erwarteten Stand entspricht.
"""
import hashlib, pathlib, sys

SOURCE = pathlib.Path("ProjektZeh/Runtime/CosmosLinuxRun.cs")
# SHA-256 ueber den Inhalt mit LF-Zeilenenden (unabhaengig von der Checkout-Einstellung).
EXPECTED_SHA256 = "4765eee35f15253e1ab57cf714d7c5795e96c3d2089e3450979399ed660e7d46"
EXPECTED_LINES = 3058
HEAD_END = 32      # Zeilen 1..32: #if, usings, namespace, pragma, Kommentar, Klassenzeile, "{"
BODY_END = 3056    # letzte Zeile des Klassenrumpfs; 3057 ist "}", 3058 ist "#endif"

# (erste Zeile, letzte Zeile, Teil). Teil "" bleibt in CosmosLinuxRun.cs. Zeilen sind 1-basiert und einschliesslich.
RANGES = [
    (33, 42, "Memory"),
    (44, 45, ""),
    (47, 63, ""),
    (65, 76, ""),
    (78, 92, ""),
    (94, 125, "Home"),
    (127, 132, ""),
    (133, 134, "Handlers"),
    (136, 137, ""),
    (139, 152, "Memory"),
    (154, 304, ""),
    (306, 307, "Handlers"),
    (309, 485, "Start"),
    (487, 550, "Files"),
    (552, 791, "Start"),
    (793, 799, "Windows"),
    (801, 961, "Start"),
    (963, 1032, "Windows"),
    (1034, 1112, "End"),
    (1114, 1153, "Start"),
    (1155, 1203, "Files"),
    (1205, 1216, "Memory"),
    (1218, 1218, ""),
    (1220, 1233, "Memory"),
    (1235, 1247, "Start"),
    (1249, 1259, ""),
    (1261, 1374, "KillProbe"),
    (1376, 1435, "Start"),
    (1437, 1506, "End"),
    (1508, 1509, "Handlers"),
    (1511, 1544, "End"),
    (1546, 1699, "Home"),
    (1701, 1727, "Files"),
    (1729, 1787, "Net"),
    (1789, 1948, "Start"),
    (1950, 1967, "End"),
    (1969, 2008, "Handlers"),
    (2010, 2070, "Memory"),
    (2072, 2086, ""),
    (2088, 2167, "Handlers"),
    (2169, 2196, ""),
    (2198, 2910, "Handlers"),
    (2912, 2912, ""),
    (2914, 3000, "Host"),
    (3002, 3056, "Memory"),
]

TOPICS = {
    "Start": "Start eines Laufs: run, Paketstart, Startmenue, Vorbereiten und Ausfuehren",
    "Files": "Dateien des Laufs: Paketdateien lesen, Wurzel bestimmen",
    "Home": "Home-Ordner und /save eines Laufs",
    "Windows": "Fensterfristen und Ausgabe fuer Starts aus dem Startmenue",
    "End": "Ende eines Laufs: Abbruch, Verlassen, Freigabe, Ergebnis",
    "Memory": "Speicherreserve, Threadplaetze und Seitentabellen-Adapter",
    "Handlers": "Bruecke zu Ring 3: Syscall-, Rueckkehr- und Fehlerbehandlung, fork, exec, Threads",
    "Net": "Netzanbindung eines Laufs",
    "Host": "Host-Schnittstellen fuer den Linux-Lauf (Zeit, Zufall, CPUs)",
    "KillProbe": "Diagnoseprobe (nur mit ZEHOS_LINUX_KILL_PROBE)",
}

def main():
    check_only = "--check" in sys.argv[1:]
    raw = SOURCE.read_bytes()
    newline = "\r\n" if b"\r\n" in raw else "\n"
    text = raw.decode("utf-8")
    bom = text.startswith("\ufeff")
    if bom: text = text[1:]
    lines = text.replace("\r\n", "\n").split("\n")
    if lines[-1] == "": lines.pop()
    digest = hashlib.sha256(("\n".join(lines) + "\n").encode("utf-8")).hexdigest()
    if len(lines) != EXPECTED_LINES or digest != EXPECTED_SHA256:
        sys.exit(f"STOP: {SOURCE} hat {len(lines)} Zeilen und SHA-256 {digest}; erwartet {EXPECTED_LINES} und {EXPECTED_SHA256}. "
                 "Die Datei wurde seit der Planung geaendert. Nichts geschrieben; anhalten und melden.")
    if "internal static unsafe class CosmosLinuxRun" not in lines[HEAD_END - 2] or lines[HEAD_END - 1] != "{":
        sys.exit("STOP: Klassenzeile nicht an der erwarteten Stelle.")
    if lines[BODY_END] != "}" or lines[BODY_END + 1] != "#endif":
        sys.exit("STOP: Dateiende nicht wie erwartet.")
    owner = {}
    for first, last, part in RANGES:
        for number in range(first, last + 1):
            if number in owner: sys.exit(f"STOP: Zeile {number} doppelt zugeordnet.")
            owner[number] = part
    parts = {}
    for number in range(HEAD_END + 1, BODY_END + 1):
        line = lines[number - 1]
        if number not in owner:
            if line.strip() != "": sys.exit(f"STOP: Zeile {number} ist nicht zugeordnet: {line!r}")
            continue
        parts.setdefault(owner[number], []).append((number, line))
    if check_only:
        print("OK: Datei entspricht dem erwarteten Stand; Zuordnung vollstaendig.")
        return
    head = lines[:HEAD_END]
    head[HEAD_END - 2] = head[HEAD_END - 2].replace("internal static unsafe class CosmosLinuxRun", "internal static unsafe partial class CosmosLinuxRun")
    pragma = next(index for index, line in enumerate(lines) if line.startswith("#pragma warning disable COSMOS0001"))
    usings_and_pragma = lines[:pragma + 2]   # #if, usings, namespace, pragma und die Leerzeile danach

    def body(entries):
        out, previous = [], None
        for number, line in entries:
            if previous is not None and number != previous + 1 and out and out[-1] != "": out.append("")
            out.append(line)
            previous = number
        while out and out[-1] == "": out.pop()
        return out

    written = {}
    written[SOURCE] = head + body(parts.get("", [])) + ["}", "#endif"]
    for part, topic in TOPICS.items():
        if part not in parts: sys.exit(f"STOP: Teil {part} hat keine Zeilen.")
        content = list(usings_and_pragma)
        content.append(f"// L0: Teil von CosmosLinuxRun ({topic}). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;")
        content.append("// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.")
        content.append("internal static unsafe partial class CosmosLinuxRun")
        content.append("{")
        content += body(parts[part])
        content += ["}", "#endif"]
        written[SOURCE.with_name(f"CosmosLinuxRun.{part}.cs")] = content
    unknown = set(parts) - set(TOPICS) - {""}
    if unknown: sys.exit(f"STOP: unbekannte Teile {unknown}")
    # Selbstpruefung: jede nicht leere Zeile des alten Rumpfs steht genau einmal in den neuen Dateien (als Multimenge).
    def bag(seq):
        counts = {}
        for item in seq:
            if item.strip(): counts[item] = counts.get(item, 0) + 1
        return counts
    old = bag(lines[HEAD_END:BODY_END])
    new = {}
    for path, content in written.items():
        start = content.index("{") + 1
        for key, value in bag(content[start:-2]).items(): new[key] = new.get(key, 0) + value
    if old != new: sys.exit("STOP: Selbstpruefung gescheitert; nichts geschrieben.")
    for path, content in written.items():
        data = (("\ufeff" if bom else "") + newline.join(content) + newline).encode("utf-8")
        path.write_bytes(data)
        print(f"geschrieben: {path} ({len(content)} Zeilen)")

if __name__ == "__main__":
    main()
