#!/usr/bin/env python3
"""Uebersetzt die Module der Abbruchprobe (CosmosAbortProbe, -p:ZehOSAbortProbe=true) mit compile-aot.sh in .aot und
schreibt sie als Hex nach ProjektZeh/Runtime/Wasm/CosmosAbortProbe.Aot.cs. Seit N5-K laeuft die Probe unter WAMR; die
.wasm-Bytes stehen als Hex-Konstanten <Name>Wasm in CosmosAbortProbe.cs und sind die Quelle. Nur unter Linux (wamrc).
Aufruf: build-abort-probe.py <wamrc>"""
import re
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
PROBE = ROOT / "ProjektZeh/Runtime/Wasm/CosmosAbortProbe.cs"
OUTPUT = ROOT / "ProjektZeh/Runtime/Wasm/CosmosAbortProbe.Aot.cs"
NAMES = ("Obedient", "Deaf", "Tight", "Seven")


def main():
    wamrc = sys.argv[1] if len(sys.argv) == 2 else sys.exit(__doc__)
    source = PROBE.read_text()
    lines = []
    with tempfile.TemporaryDirectory() as work:
        for name in NAMES:
            match = re.search(rf'const string {name}Wasm =\s*"([0-9a-f]+)";', source)
            if match is None:
                sys.exit(f"{name}: Modul in {PROBE.name} nicht gefunden")
            wasm = Path(work) / f"{name}.wasm"
            aot = Path(work) / f"{name}.aot"
            wasm.write_bytes(bytes.fromhex(match.group(1)))
            report = subprocess.run(["bash", str(HERE / "compile-aot.sh"), wamrc, str(wasm), str(aot)],
                                    check=True, capture_output=True, text=True).stdout.strip().splitlines()[-1]
            lines.append(f"    // {report}")
            lines.append(f'    private static readonly byte[] {name}Aot = Convert.FromHexString("{aot.read_bytes().hex()}");')
    tool = subprocess.run([wamrc, "--version"], check=True, capture_output=True, text=True).stdout.splitlines()[0]
    sha = subprocess.run(["sha256sum", wamrc], check=True, capture_output=True, text=True).stdout[:64]
    OUTPUT.write_text(
        "// ZehOS: von Native/AotProbe/fixture/build-abort-probe.py erzeugt, nicht von Hand aendern.\n"
        f"// Werkzeug: {tool} (SHA-256 {sha})\n"
        "#if ZEHOS_ABORT_PROBE && ZEHOS_WASM_AOT\n"
        "using System;\n\nnamespace ProjektZeh.Runtime.Wasm;\n\n"
        "internal static partial class CosmosAbortProbe\n{\n" + "\n".join(lines) + "\n}\n#endif\n", newline="\n")


if __name__ == "__main__":
    main()
