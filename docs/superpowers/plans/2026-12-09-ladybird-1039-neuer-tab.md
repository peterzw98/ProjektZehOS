# #1039: Adresse im neuen Tab unter Last – Befund auf nuc (09.12.2026)

Stand: Ursache der Fälle „Gast schließt mitten in der Antwort“ (a) und „Startseite mit Ladekringel“ (c) aus dem Befund vom
08.12. **nicht** belegt; beide ließen sich auf nuc nicht nachstellen. Startseite und Adresse liefen in 200 von 225 Versuchen um die Wette, ein
Abbruch oder Rückfall auf die Startseite folgte daraus nie. Kein Ladybird-Patch.

## Aufbau

- Probe `scripts/test-ladybird-newtab-guest.py`: mehrere Gäste gleichzeitig (KVM, eine vCPU), je Versuch Strg+T, Strg+L,
  Adresse, Enter, Strg+W; Testseite rund 750 KiB, die ihr `load` zurückmeldet. Einordnung a/b/c wie `finab.py` im Befund,
  aber am Server gemessen (Schreibfehler = Abbruch durch den Gast). Fest liegen zwischen Strg+T und Strg+L 1,5 s, bis zum
  Tippen der Adresse weitere 0,6 s. `--sweep` setzt die erste Wartezeit reihum auf 0,1 bis 1,9 s (Schritt 0,2 s, je Wert
  dreimal in 30 Versuchen), die Adresse beginnt dann 0,14 bis 2,66 s nach Strg+T, plus Tippzeit.
- Kernel: `master` `eabb15ca3` als Prüfbau (`-p:ZehOSLinuxRun=true`, Spiegel `LINUXRUN OUT`), nur für diese Diagnose mit
  `LADYBIRD_SESSION_HISTORY_DEBUG=1` in `LinuxRunEnvironment.Defaults` (nicht im Branch). Damit schreibt die UI von Ladybird
  `[History]`-Zeilen (`load`, `did-start-navigation`, …) ins serielle Protokoll; `--decode` gibt sie aus, `--auswerten`
  zählt daraus die Ladephasen unten. Ohne diesen Prüfbau gibt es die Zeilen nicht.
- Platte: Konto und Ladybird aus dem Paketserver, angelegt mit `prepare` von `scripts/test-ladybird-hostlast-guest.py` aus
  #1029 (Branch `fix/lb-1029-hostlast`, noch nicht in `master`): leere Platte über `scripts/linux-root-disk.py`, erste
  Anmeldung legt das Konto an, `net dhcp`, `pkg update`, `pkg install ladybird`. Je Gast eine Überlagerung, die Platte bleibt
  unverändert.
- Aus einem Terminal startet Ladybird nicht (`/dev/zehos`: ENODEV); Umgebungsvariablen erreichen den Menüstart nur über den
  Kernel.

## Läufe (nuc, Celeron, 4 CPUs, 7,6 GiB)

Gezählt mit `--auswerten`; die ersten zwei Versuche je Gast (kalter Start von Ladybird) stehen getrennt.

| Lauf | Gäste × RAM | Host-Last | Verzögerung | Versuche | ok | a | b | c | davon Kaltstart (Versuch 1–2) |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| d1 | 3 × 2048 MiB | 1 Rechenprozess | 1,5 s | 75 | 51 | 0 | 12 | 12 | 6: alle c |
| d2 | 2 × 3072 MiB | 2 Rechenprozesse | 1,5 s | 60 | 54 | 0 | 4 | 2 | 4: alle ok |
| d3 | 3 × 2048 MiB | 1 Rechenprozess | `--sweep` | 90 | 89 | 0 | 0 | 1 | 6: 5 ok, 1 c |

Ohne Kaltstart: d1 69 Versuche (ok 51, b 12, c 6), d2 56 (ok 50, b 4, c 2), d3 84 (alle ok). Der Befund lief mit sechs
Gästen zu 6144 MiB auf 22 Host-CPUs; das geht auf nuc nicht. Der Prüfbau spiegelt jede Programmausgabe seriell und ist
dadurch langsamer als der Standardbau.

## Beobachtungen

1. **Wettlauf ohne Abbruch.** In 200 der 225 Versuche kam die Adresse in der UI an (`reason=load`), nachdem der
   WebContent-Prozess die Navigation zur Startseite des neuen Tabs begonnen (`did-start-navigation`), aber noch nicht
   übernommen hatte (`url` noch `about:blank`); in den übrigen 25 noch bevor er sie begann (darunter alle 16 b). In keinem
   Versuch war die Startseite vor der Adresse übernommen, in keinem wurde sie danach noch übernommen (kein Rückfall auf die
   Startseite), und kein Versuch endete als a. Das passt zum Code: `CanonicalNavigable::set_the_ongoing_navigation` beendet
   eine überholte, noch nicht übernommene Navigation sauber; nur eine schon übernommene (`Finalizing`) läuft zu Ende und beendet
   die neue dabei nicht (aus dem Code gelesen; dieser Fall ist hier nicht aufgetreten).
2. **b und c in einem gemeinsamen Stillstand.** Alle 16 b und alle c außerhalb des Kaltstarts fielen in je ein Zeitfenster,
   in dem alle Gäste des Laufs gleichzeitig scheiterten: d1 06:31:56–06:34:17 (je Gast erst c, dann vier b, dann c; Versuche
   14/15–19/20), d2 07:04:22–07:05:17 (je Gast c, dann zwei b; Versuche 25/26–27/28). Davor und danach lud jeder Versuch.
   Gleichzeitig in getrennten Gästen deutet das am ehesten auf einen gemeinsamen Engpass am Host: 4 CPUs für drei Gäste (bzw.
   zwei mit 3072 MiB), Rechenprozesse, Probe und QEMU-Ein-/Ausgabe, und 6 GiB Gast-RAM auf 7,6 GiB. Welche Ressource
   knapp war (CPU, Speicher, Ein-/Ausgabe), ist nicht gemessen. Für die b-Fälle zeigen die `[History]`-Zeilen: Die UI hatte
   die getippte Adresse jedes Mal übernommen (`reason=load`), die Eingabe kam also an. In 14 der 16 begann der
   WebContent-Prozess des neuen Tabs weder die Startseite noch die Adresse; in 2 (d2, Gast 0, Versuche 27 und 28) begann er
   die Navigation zur Adresse, die Anfrage erreichte den Server aber nicht binnen 20 s. Ein Überlauf des Eingabepuffers wie in
   #1029 war hier also nicht der Ort des Verlusts; ob dieselbe Host-Überlast auch hinter den Fällen von #1029 steht, ist damit
   nicht entschieden.
3. **c: verloren oder nur langsam, nicht unterscheidbar.** Bei allen c war die Antwort vollständig geschrieben, aber `load`
   kam nicht binnen 20 s. `spaeter_geladen` ist nur in einem Fall wahr (d1, Gast 1, Versuch 2); es sieht aber nur etwa 2 s über
   die Frist hinaus, weil der Tab danach mit Strg+W schließt. Ob die übrigen c noch geladen hätten, zeigen die Läufe nicht.
   Alle acht c außerhalb des Kaltstarts fallen in den Stillstand aus Beobachtung 2, die übrigen sieben sind Kaltstarts. Den Fall
   „Startseite mit Ladekringel“ des Befunds zeigte kein Foto.

## Möglicher Weg für a (Vermutung, nicht belegt)

Ein Abbruch mitten in der Antwort mit Rückfall auf die Startseite entsteht im Code, wenn die Navigation zur Adresse endet,
während ihr Dokument schon Daten empfängt: `end_navigation` → `abandon_populated_document` → `Document::abort` stoppt die
Antwort (Gast-FIN). Außer einer neueren Navigation beendet sie `cancel_navigation_for_client`, wenn der WebContent-Prozess,
der die Seite aufbaut, wegfällt. Zu Beobachtung 2 passt, dass neue WebContent-Prozesse bei einem Stillstand am Host stehen bleiben können.
Nachzuweisen wäre das mit demselben Prüfbau bei sechs Gästen auf einem größeren Host.

## Offen

- a und c des Befunds nachstellen (größerer Host, sechs Gäste, 6144 MiB, Standardbau ohne Spiegel); dabei die
  `[History]`-Zeilen um jeden Fall a auswerten.
- Den gemeinsamen Stillstand aus Beobachtung 2 eingrenzen (Host-CPU, Speicher, Ein-/Ausgabe mitschreiben) und prüfen, ob er
  auch hinter den Fällen von #1029 steht.
- c mit längerer Nachfrist vor Strg+W messen, um „verloren“ von „nur langsam“ zu trennen.
- VMware und echte Hardware nicht geprüft.
