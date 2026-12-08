#!/usr/bin/env python3
"""Schreibt paket-inventar.txt (stdout): ELF-Abhaengigkeiten der ausgelieferten Programme, vcpkg-Archive je Linkzeile, Lizenztexte, FFmpeg-Lizenz.

Aufruf: inventar.py <pakete> <build/bin> <sysroot> <linkline-ordner>   (pakete: Ausgabe von paketieren.py)
"""
import hashlib
from pathlib import Path
import re
import shlex
import subprocess
import sys

packages, unstripped, sysroot, lines = (Path(a).resolve() for a in sys.argv[1:5])
sha = lambda p: hashlib.sha256(p.read_bytes()).hexdigest()
programs = sorted((packages / "ladybird/files/usr/lib/ladybird/bin").iterdir(), key=lambda p: p.name)
assert len(programs) == 13
loader = sysroot / "lib/ld-musl-x86_64.so.1"

print("""ELF- und Lizenzinventar zu ladybird 0.0.0-r5

Ergaenzung zu elf-und-lizenzen.txt (Ausgabe von check-headless.sh am Bauplatz, ungestrippte Programme), erzeugt mit rezept/inventar.py:
Mit readelf, dem musl-Loader und den Bibliotheken des Sysroots (bytegleich mit den Katalogpaketen musl 1.2.6-r3, libcxx 15.2.0-r5, openssl 3.5.9-r2,
libcurl 8.23.0-r2, libzehos 1.1.0-r1) an den ausgelieferten, gestrippten Programmen geprueft; die Archivlisten stammen aus nr3/linkline-*.txt.
""")
for program in programs:
    print(f"== {program.name} ==\nungestrippt {sha(unstripped / program.name)}\nausgeliefert {sha(program)}")
    headers = subprocess.check_output(["readelf", "-lW", program], text=True, env={"LC_ALL": "C", "PATH": "/usr/bin:/bin"})
    interpreter = re.search(r"\[Requesting program interpreter: (.*)\]", headers)
    assert interpreter and interpreter[1] == "/lib/ld-musl-x86_64.so.1"
    print(f"      {interpreter[0]}\n\t/lib/ld-musl-x86_64.so.1")
    listed = subprocess.run([loader, "--library-path", f"{sysroot}/usr/lib:{sysroot}/lib", "--list", program], text=True, capture_output=True)
    assert listed.returncode == 0 and not listed.stderr, listed.stderr
    found = {}
    for line in listed.stdout.splitlines():
        if "=>" in line:
            name, _, path = line.split()[:3]
            path = path.removeprefix(str(sysroot))
            found[name] = "/lib/ld-musl-x86_64.so.1" if name == "libc.musl-x86_64.so.1" else path
            assert found[name].startswith(("/usr/lib/lib", "/lib/")), line
    print("".join(f"\t{n} => {p}\n" for n, p in sorted(found.items())))

print("Statische vcpkg-Archive je Ziel (aus den Linkzeilen)")
for program in programs:
    words = shlex.split((lines / f"linkline-{program.name}.txt").read_text())
    for archive in sorted({w.split("vcpkg_installed/x64-linux/", 1)[1] for w in words if "vcpkg_installed/x64-linux/" in w and w.endswith(".a")}):
        print(f"{program.name}\t{archive}")

print("\nLizenztexte der vcpkg-Ports (usr/share/licenses/ladybird-libs/<port>/copyright, SHA-256)")
for text in sorted((packages / "ladybird-libs/files/usr/share/licenses/ladybird-libs").glob("*/copyright")):
    print(f"{text.parent.name}\t{sha(text)}")

web = next(p for p in programs if p.name == "WebContent").read_bytes()
config = re.search(rb"--prefix=[^\0]*--disable-vulkan[^\0]*", web)[0].decode()
assert not re.search(r"--enable-(gpl|version3|nonfree)\b", config)
print("\nFFmpeg-Konfiguration (Zeichenkette im Programm WebContent; keine Schalter --enable-gpl, --enable-version3, --enable-nonfree)")
print(config)
for text in sorted(set(re.findall(rb"lib(?:avcodec|avutil) license: [^\0]*", web))):
    print(text.decode())
print("\nRust-Crates: Cargo.lock und Libraries/LibJS/Flap/Cargo.lock unveraendert gegenueber r2; Liste mit Lizenzen in elf-und-lizenzen.txt.")
