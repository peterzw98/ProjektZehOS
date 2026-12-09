# #1039: Adresse im neuen Tab unter Last – Befund auf nuc (09.12.2026)

Stand: Ursache der Fälle „Gast schließt mitten in der Antwort“ (a) und „Startseite mit Ladekringel“ (c) aus dem Befund vom
08.12. **nicht** belegt; beide ließen sich auf nuc nicht nachstellen. Die Vermutung „Startseite und Adresse laufen um die Wette“
ist in 225 Versuchen nicht aufgetreten. Kein Ladybird-Patch.

## Aufbau

- Probe `scripts/test-ladybird-newtab-guest.py`: mehrere Gäste gleichzeitig (KVM, eine vCPU), je Versuch Strg+T, Strg+L,
  Adresse, Enter, Strg+W; Testseite rund 750 KiB, die ihr `load` zurückmeldet. Einordnung a/b/c wie `finab.py` im Befund,
  aber am Server gemessen (Schreibfehler = Abbruch durch den Gast). `--sweep` verschiebt die Adresse reihum 0,1 bis 1,9 s
  hinter Strg+T, damit sie die Startseite des neuen Tabs in jeder Ladephase trifft.
- Kernel: `master` `eabb15ca3` als Prüfbau (`-p:ZehOSLinuxRun=true`, Spiegel `LINUXRUN OUT`), nur für diese Diagnose mit
  `LADYBIRD_SESSION_HISTORY_DEBUG=1` in `LinuxRunEnvironment.Defaults` (nicht im Branch). Damit schreibt die UI von Ladybird
  `[History]`-Zeilen (`load`, `did-start-navigation`, …) ins serielle Protokoll; `--decode` gibt sie aus.
- Platte: Konto und Ladybird aus dem Paketserver (Vorbereitung aus #1029), je Gast eine Überlagerung.
- Aus einem Terminal startet Ladybird nicht (`/dev/zehos`: ENODEV); Umgebungsvariablen erreichen den Menüstart nur über den
  Kernel.

## Läufe (nuc, Celeron, 4 CPUs, 7,6 GiB)

| Lauf | Gäste × RAM | Host-Last | Verzögerung | Versuche | ok | a | b | c |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| d1 | 3 × 2048 MiB | 1 Rechenprozess | 1,5 s | 75 | 51 | 0 | 12 | 12 |
| d2 | 2 × 3072 MiB | 2 Rechenprozesse | 1,5 s | 60 | 54 | 0 | 4 | 2 |
| d3 | 3 × 2048 MiB | 1 Rechenprozess | 0,1–1,9 s | 90 | 89 | 0 | 0 | 1 |

Der Befund lief mit sechs Gästen zu 6144 MiB auf 22 Host-CPUs; das geht auf nuc nicht. Der Prüfbau spiegelt jede
Programmausgabe seriell und ist dadurch langsamer als der Standardbau.

## Beobachtungen

1. **Wettlauf ohne Abbruch.** In 207 der 225 Versuche kam die Adresse, während die Navigation zur Startseite des neuen Tabs
   lief (`did-start-navigation` der Startseite, noch kein Eintrag); in keinem davon brach die Navigation ab, kein Tab fiel auf
   die Startseite zurück. Das passt zum Code: `CanonicalNavigable::set_the_ongoing_navigation` beendet eine überholte, noch
   nicht übernommene Navigation sauber; nur eine schon übernommene (`Finalizing`) läuft zu Ende und beendet die neue dabei nicht (aus dem Code gelesen; dieser Fall ist hier nicht sicher aufgetreten, weil keine Startseite vor der Adresse übernommen war).
2. **b ohne Eingabeverlust.** Alle 16 Fälle b kamen in Schüben (d1: Versuch 15/16–19 in allen drei Gästen, d2: 25/26–28 in
   beiden), zeitgleich über die Gäste, nicht nach Versuchsnummer. Die UI meldete jedes Mal `reason=load` mit der getippten
   Adresse – die Eingabe kam also an –, aber der WebContent-Prozess des neuen Tabs begann weder die Startseite noch die Adresse
   (`did-start-navigation` fehlt). Das ist ein anderer Weg als der Überlauf des Eingabepuffers aus #1029.
3. **c meist nur langsam.** Die Fälle c hier zeigen die Seite schon an (Titel „Probe n“), nur `load` kam nicht binnen 20 s
   (großes DOM, serieller Spiegel). Den Fall „Startseite mit Ladekringel“ des Befunds zeigte kein Foto.

## Möglicher Weg für a (Vermutung, nicht belegt)

Ein Abbruch mitten in der Antwort mit Rückfall auf die Startseite entsteht im Code, wenn die Navigation zur Adresse endet,
während ihr Dokument schon Daten empfängt: `end_navigation` → `abandon_populated_document` → `Document::abort` stoppt die
Antwort (Gast-FIN). Außer einer neueren Navigation beendet sie `cancel_navigation_for_client`, wenn der WebContent-Prozess,
der die Seite aufbaut, wegfällt. Zu Beobachtung 2 passt, dass neue WebContent-Prozesse unter Last stehen bleiben können.
Nachzuweisen wäre das mit demselben Prüfbau bei sechs Gästen auf einem größeren Host.

## Offen

- a und c des Befunds nachstellen (größerer Host, sechs Gäste, 6144 MiB, Standardbau ohne Spiegel); dabei die
  `[History]`-Zeilen um jeden Fall a auswerten.
- Warum neue WebContent-Prozesse in Schüben nicht anlaufen (Beobachtung 2); betrifft auch #1029.
- VMware und echte Hardware nicht geprüft.
