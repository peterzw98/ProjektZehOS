# Gastprüfung Einstellungen (SE, #1064)

Stand: `feature/bedienbarkeit-se`, Basis `origin/feature/bedienbarkeit` b4a50428b. QEMU mit KVM auf MSI, `-cpu qemu64,+rdrand,+rdseed`, q35, 512 MiB,
e1000e, je Lauf eine frische Datenplatte (`tools.create_disk`, nie `.tools/qemu/data-fat32.img`). Probe außerhalb des Repos: Ersteinrichtung `tester`
(Admin), `user add bob user`, alle Seiten der Einstellungen per Pfeiltasten mit Bild je Seite, Abmelden, Anmeldung als `bob`, dieselbe Runde.
Jeder Lauf ohne `Error`-Zeilen im seriellen Protokoll, Kennwort nicht im Protokoll.

| Nr. | Prüfung | Ergebnis |
| --- | --- | --- |
| SE-1 | Standard, 1920×1080 (`-vga std`), Admin: 14 Seiten (System bis Tastenkürzel), Inhalt je Seite | bestanden |
| SE-2 | Standard, 1920×1080, normaler Benutzer: nur System, Konto, Anzeige, Personalisierung, Bedienhilfen, Desktop & Leiste, Ton, Tastenkürzel | bestanden |
| SE-3 | Standard, 1024×768 (`-vga vmware`), Admin und normaler Benutzer | Befund 1 behoben, Befund 2 offen |
| SE-4 | Recovery (`-p:ZehOSRecovery=true`), Textshell, Anmeldung, F4, Admin: 13 Seiten ohne *Speicher*; normaler Benutzer wie SE-2 | bestanden |

Befunde:

1. **Behoben:** *Benutzer* bei 1024×768: der dritte Knopf zeigte „Rolle aende“. Er bekommt jetzt die Breite seiner Beschriftung, die beiden anderen teilen
   den Rest (`UsersPage.Layout`, Test `ListButtons_ShowWholeLabels`). Nach dem Fix im Gast ungekappt.
2. **Offen (P3):** *System* bei 1024×768: die Zeile „Speicher (Bytes) …“ fehlt, weil die Seite nicht rollt und nur zeigt, was passt (bekannte Grenze aus S1).
3. **Offen (P3):** Die Kennwortfrage von `user add` im Terminal zeigt „12?128“: Der Gedankenstrich fehlt in der Terminalschrift (`AccountShellCommands.cs`).
4. **Hinweis:** *Speicher* listet auch `cdrom0`. Einbinden fragt dann mit Laufwerksnamen nach; nicht ausprobiert.

Nicht geprüft (offen): Bedienschritte der Pruefliste aus dem Plan (Konto anlegen/Rolle/Löschen in der Seite ist aus S2 belegt; feste Adresse mit Neustart,
Zeitabgleich und Hoher Kontrast aus S3/S4/S9 belegt; Aus- und Einhängen, Paket installieren/entfernen in „Apps“, Update suchen, Taskleiste ändern hier nicht
erneut), Sicherheits-Recovery und Installer, VMware, TCG.
