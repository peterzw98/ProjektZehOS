# Csharp.AotProbe

Probe fuer Versuch N1: ein C#-Programm (NativeAOT, linux-musl-x64), das je Stufe (`hello gc threads timer file throw idle env`)
eine Zeile `AOTPROBE <stufe> OK` schreibt. Es dient nur dem Nachweis auf der ZehOS-ABI, nicht dem Betrieb.
Bau (vom Repo-Stamm): siehe `docs/superpowers/plans/2026-12-09-pakete-ap-n1-csharp-laufzeit.md`, Schritt 2 (Podman statt Docker moeglich).
