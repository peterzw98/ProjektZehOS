# Versuchsprotokoll N5: Dekompressor im Kernel

| | |
| --- | --- |
| Phase | [N Nachweise](2026-12-09-pakete-stufen-phase-n-nachweise.md) |
| Modellstufe | Erkundung (mindestens Sonnet 5.5) |
| Braucht | Baurechner mit Cosmos-Feed; Gastrechner mit KVM |
| Liefert | Entscheidungsvorlage für P3 (Bibliothek, oder „geht nicht“) |
| Branch | `experiment/n5-dekompressor` von `master`; wird nicht gemergt |
| Regeln | [00-regeln](2026-12-09-pakete-ap-00-regeln.md) zuerst lesen |

## Frage

Läuft ein rein verwalteter Zstandard-Dekompressor im ZehOS-Kernel (Cosmos, NativeAOT, ohne libc)? Wie schnell, mit wie viel Speicher, und wie
viel größer wird das Kernelabbild?

Das Format ist in [Paketformat 3](../specs/2026-12-09-paketformat-3.md), Abschnitt 6, auf `zstd` festgelegt. Zeigt der Versuch, dass Zstandard
nicht trägt, nennt der Bericht die Alternative; das Format wird dann vor P0b angepasst.

## Kandidaten

| Bibliothek | Stand laut Recherche (nicht nachgeprüft) | Rolle |
| --- | --- | --- |
| ZstdSharp.Port | MIT, „port of zstd library to C#“, ohne native Abhängigkeit, Version 0.9.1 (November 2026), nutzt `System.Runtime.Intrinsics` mit Software-Rückfall und `unsafe` | erster Kandidat |
| SharpZipLib | MIT, rein C#, Version 1.4.2 (Januar 2023), kann Deflate/GZip, kein Zstandard | Rückfall, falls Zstandard nicht trägt |
| `System.IO.Compression` | braucht eine native Bibliothek | scheidet aus |

Vor dem ersten Schritt aus den Primärquellen (NuGet-Seite, Repository, Lizenzdatei) bestätigen: Lizenz, aktuelle Version, Zielframeworks,
Abhängigkeiten. Weicht etwas ab, steht es im Bericht.

## Was du **nicht** tust

- Die Bibliothek nicht in den Normalbau aufnehmen. Sie hängt nur am Probeschalter.
- Kein Paketformat ändern, keinen Paketcode anfassen.

## Schritte

### 1. Testdaten (auf dem Baurechner)

```bash
mkdir -p /tmp/n5 && cd /tmp/n5
head -c 67108864 /dev/urandom > zufall.bin                                  # 64 MiB, nicht komprimierbar
python3 -c "import sys; sys.stdout.buffer.write((b'ZehOS Paketinhalt ' * 4096) * 1024)" > text.bin   # rund 70 MiB, gut komprimierbar
cp <Pfad zu einer großen Programmdatei, etwa WebContent aus dem Ladybird-Paket> programm.bin
for f in zufall text programm; do zstd -19 -o $f.zst $f.bin; sha256sum $f.bin; ls -l $f.bin $f.zst; done
```

### 2. Hosttest (zeigt nur, dass die Bibliothek grundsätzlich arbeitet)

Auf dem Experiment-Branch im Testprojekt eine `PackageReference` auf den Kandidaten und einen Test, der jede der drei `.zst`-Dateien **als
Strom** entpackt (64-KiB-Puffer, nie die ganze Datei im Speicher), dabei SHA-256 bildet und mit Schritt 1 vergleicht. Zusätzlich drei
Fehlerfälle: abgeschnittene Datei, ein umgekipptes Byte in der Mitte, eine Datei, deren Inhalt länger ist als die erwartete Größe (der Test
bricht nach der erwarteten Größe ab und meldet das).

### 3. Probe im Kernel

Nach dem Muster der vorhandenen Probe (`ZehOSThreadProbe`: Zeile in `ProjektZeh/ProjektZeh.csproj:29`, Datei `CosmosThreadProbe.cs`, Aufruf in
`Kernel.cs` nahe Zeile 802):

- neuer Schalter `ZehOSZstdProbe` in `ProjektZeh.csproj` mit `DefineConstants … ZEHOS_ZSTD_PROBE` und einer **bedingten**
  `PackageReference` (`Condition="'$(ZehOSZstdProbe)' == 'true'"`)
- neue Datei `ProjektZeh/Runtime/CosmosZstdProbe.cs` (ganz in `#if ZEHOS_ZSTD_PROBE`), die nach dem Einbinden von `/data` die drei Dateien
  aus `/data/n5/` als Strom entpackt, SHA-256 bildet und je Datei eine serielle Zeile schreibt:
  `ZSTDPROBE <name> sha=<hex> bytes=<n> ms=<dauer> ok=<true|false>`; bei einer Ausnahme `ZSTDPROBE <name> FAIL <Typ>: <Meldung>`
- Aufruf an derselben Stelle wie die Thread-Probe, hinter `#if ZEHOS_ZSTD_PROBE`

Bauen:

```bash
cosmos build --project ProjektZeh/ProjektZeh.csproj --arch x64 --config Release           # Vergleichsgröße ohne Probe
ls -l ProjektZeh/output-x64/ProjektZeh.elf
dotnet build ProjektZeh/ProjektZeh.csproj --configuration Release -p:ZehOSZstdProbe=true
ls -l ProjektZeh/output-x64/ProjektZeh.elf
```

Scheitert schon der Bau (ILC, Trimmer, fehlende API in Cosmos): Fehlermeldung wörtlich sichern, **einen** Versuch mit dem zweiten Kandidaten
(SharpZipLib mit gzip-Dateien statt zstd), dann berichten.

### 4. Gastlauf

Die drei `.zst`-Dateien auf eine Platte (`scripts/linux-root-disk.py` mit einem tar, das einen Ordner `n5/` enthält, `--dest n5`), Gast mit dem
Probe-ISO starten, serielle Ausgabe lesen. Mit `--smp 1` und `--smp 4`, je drei Läufe. Danach einmal in VMware, falls sich dort eine Platte
anbinden lässt; sonst „VMware offen“.

### 5. Messen

| Größe | Wie |
| --- | --- |
| Durchsatz | `bytes / ms` aus den `ZSTDPROBE`-Zeilen, je Datei, Mittel aus drei Läufen |
| Speicher | freier Kernelspeicher vor und nach der Probe (Wert aus `CosmosSystemInfo`, als weitere serielle Zeile ausgeben) |
| Abbildgröße | Differenz der zwei `ls -l` aus Schritt 3 |
| Vergleich | Zeit, um dieselben entpackten Bytes nur zu lesen und zu hashen (ohne Entpacken), als Bezugswert |

## Abbruchkriterien

- Bau scheitert mit beiden Kandidaten: berichten („geht nicht“ ist ein gültiges Ergebnis).
- Zwei Arbeitstage Aufwand erreicht: berichten.

## Bericht

Datei `docs/superpowers/specs/<Datum>-n5-dekompressor-bericht.md`, Doku-PR nach `master`. Inhalt:

1. bestätigte Angaben zu Lizenz, Version und Abhängigkeiten der Kandidaten (mit Quelle)
2. Ergebnis Hosttest, Bau, Gast (`--smp 1` und `4`), VMware
3. Messwerte aus Schritt 5
4. Empfehlung: Bibliothek und Version für P3, oder Zstandard verwerfen (dann Vorschlag für das Format)
5. Hinweise für P3: nötige Bauschalter, beobachtete Warnungen, Mindestpuffer

## Fertig, wenn

- Hosttest und Bau versucht sind und, wenn der Bau gelang, der Gastlauf gelaufen ist,
- der Bericht als Doku-PR offen ist und `experiment/n5-dekompressor` gepusht ist.
