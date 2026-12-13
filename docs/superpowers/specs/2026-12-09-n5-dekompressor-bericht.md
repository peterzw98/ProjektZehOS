# N5-Bericht: Zstandard-Dekompressor im Kernel

Versuch nach [Protokoll N5](../plans/2026-12-09-pakete-ap-n5-dekompressor.md) (Issue #1121). Experiment-Branch `experiment/n5-dekompressor` @ `5b345fec0`
(nicht für `master`). Messung am 9. Dezember 2026 auf MSI, QEMU/KVM.

## 1. Bestätigte Angaben (Quelle: NuGet-Nuspec 0.9.1, `api.nuget.org/v3-flatcontainer`)

| | |
| --- | --- |
| ZstdSharp.Port | 0.9.1 (neueste), Lizenz MIT, Autor Oleg Stepanischev, Quelle `github.com/oleg-st/ZstdSharp` Commit `a241a74ab` |
| Zielframeworks | net5.0 bis net9.0, netcoreapp3.1, netstandard2.0/2.1, net462; für net10.0 greift `lib/net9.0` |
| Abhängigkeiten | für net9.0 keine |
| SharpZipLib | nicht versucht (Zstandard trug) |

## 2. Ergebnis

- **Hosttest:** 6 von 6 bestanden (`ZstdSharpExperimentTests`): drei Dateien als Strom (64-KiB-Puffer), SHA-256 gleich wie Original; abgeschnittene Datei
  wirft `EndOfStreamException`; ein umgekipptes Byte in der Mitte von `programm.zst` wirft; Überlänge wird vom Aufrufer nach der erwarteten Größe erkannt (die Bibliothek stoppt nicht von selbst).
- **Bau, erster Versuch: gescheitert.** Wörtlich: `ld.lld : error : undefined symbol: RhGetCurrentThunkContext`. Ursache: ZstdSharp legt Delegates auf statische Methoden an
  (`ZSTD_BlockCompressor_f`, `ZSTD_getAllMatchesFn`, Kompressorseite); ILC erzeugt dafür `ReverseOpenStaticDelegateStub`s, die das Symbol brauchen. Cosmos liefert es nicht
  (steht in der Liste fehlender `Rh*`-Symbole in `Cosmos.Kernel.Tests.Runtime/Kernel.cs`). Der Dekompressor ruft diese Stubs nie auf.
- **Bau, zweiter Versuch gelungen:** eine C-Datei `ProjektZeh/Native/ZstdProbe/thunk_stub.c` (`void *RhGetCurrentThunkContext(void){return 0;}`, nur mit `-p:ZehOSZstdThunkStub=true`). 0 Warnungen, Exit 0.
  Das ist ein Umweg im ZehOS-Baum, kein Cosmos-Patch; ob P3 ihn so übernimmt oder Cosmos das Symbol liefern soll, entscheidet der Senior.
- **Gast `--smp 1` und `--smp 4`, je 3 Läufe:** alle drei Dateien, SHA-256 und Bytezahl gleich den Originalen, `ok=true`, keine Ausnahme, kein Absturz.
  Hashen mit BouncyCastle (`Sha256Digest`): `IncrementalHash` wirft im Kernel `TypeInitializationException`.
- **VMware:** offen (nicht versucht). TCG: nicht versucht. Fehlerfälle (kaputte Datei) nur im Host geprüft, nicht im Gast.

## 3. Messwerte (Mittel aus 3 Läufen; Gast 512 MiB, Platte AHCI, Datei auf FAT32)

| Datei | entpackt | `.zst` | smp1 Entpacken+Hash | smp4 Entpacken+Hash | nur SHA-256 (smp1/smp4) | `.zst` lesen+hashen (smp1) |
| --- | --- | --- | --- | --- | --- | --- |
| zufall | 64 MiB | 64 MiB | 1821 ms (37 MB/s) | 1694 ms (40 MB/s) | 641 / 600 ms | 1693 ms |
| text | 72 MiB | 6 KiB | 745 ms (101 MB/s) | 695 ms (109 MB/s) | 689 / 654 ms | 0 ms |
| programm (WebContent) | 137 MiB | 35 MiB | 2293 ms (63 MB/s) | 2260 ms (64 MB/s) | 1252 / 1249 ms | 923 ms |

- **Korrigiert nach Review (#1129):** Die Spalte „`.zst` lesen+hashen“ misst Lesen **und** SHA-256 der `.zst` (`Raw()` in `CosmosZstdProbe.cs`). Reines Lesen = Spalte minus
  SHA-256 der `.zst`-Größe (bei rund 110 MB/s): `programm` 923 − rund 330 = rund 590 ms für 35 MiB, also rund 60 MB/s (nicht 39); `zufall` 1693 − rund 600 = rund 1050 ms für 64 MiB, ebenfalls rund 60 MB/s.
- **Engpass sind Platte (rund 60 MB/s) und SHA-256 (rund 105 bis 115 MB/s), nicht der Dekompressor.** `programm`: Entpacken ≈ 2293 − (rund 590 Lesen + 1252 Hash der 137 MiB) = rund 450 ms,
  das sind rund 300 MB/s Ausgabe (eine frühere Fassung nannte 120 ms und „1 GB/s“: falsch, weil der Hash doppelt gezählt wurde). Abschätzung aus Differenzen, kein eigener Zeitgeber, daher
  unsicher; belastbar ist nur: Entpacken kostet gegenüber Lesen und Hashen wenig.
- **Speicher:** freier Kernelspeicher vor/nach der Probe: smp1 482,06 → 466,46 MB (−15,6 MB), smp4 478,51 → 462,91 MB (−15,6 MB). Der Rückgang bleibt nach der Probe bestehen
  (Heap, kein Rücklauf); wie viel davon ZstdSharp ist (Fensterpuffer, Tabellen) und wie viel Puffer/Hash, wurde nicht getrennt gemessen.
- **Abbildgröße (`ProjektZeh.elf`):** ohne Probe 26 727 872 Byte, mit Probe 27 260 152 Byte: **+532 280 Byte (+2,0 %)**, enthält auch den Probecode (rund 3 KiB) und den Stub. Der Anteil des Kompressorcodes (nur Dekompression nötig) und mögliches Trimmen wurden nicht untersucht.

## 4. Empfehlung für P3

**ZstdSharp.Port 0.9.1 ist verwendbar** (Lizenz MIT, keine Abhängigkeit, läuft im Kernel, Zusatz rund 0,5 MB). Das Format `zstd` aus Paketformat 3 bleibt. Vorbehalte: der Umweg
mit `RhGetCurrentThunkContext` (oder Cosmos liefert das Symbol), die nicht getrennte Speichermessung und VMware.

## 5. Hinweise für P3

- Der Stub liefert 0: ein späterer Aufruf eines Delegate-Stubs liefe auf Nullkontext; besser abbrechen (im Entscheidungstext von P3 festhalten). Die `Rh*`-Liste in Cosmos `Kernel.cs` wurde nicht selbst nachgeprüft.
- Der Test mit umgekipptem Byte gilt nur für dieses Byte: die SHA-256 im Paket bleibt Pflicht, Zstd-Prüfsumme ersetzt sie nicht.
- Linker braucht `RhGetCurrentThunkContext` (siehe oben); ohne ihn bricht der native Bau ab.
- Hash im Kernel mit BouncyCastle, nicht mit `System.Security.Cryptography.IncrementalHash`.
- Puffer 64 KiB genügte; Strom lesen, nie die ganze Datei in den Speicher. Überlänge selbst begrenzen (die Bibliothek tut es nicht).
- Probebau: `ZehOSZstdProbe=true` (+ `ZehOSZstdThunkStub=true`); Testdaten und Platte siehe Protokoll Schritt 1 und 4 (Platte: `scripts/linux-root-disk.py`, `--dest n5`).
- Nicht geprüft: VMware, TCG, Fehlerfälle im Gast, Verhalten bei mehreren gleichzeitigen Entpackern.
