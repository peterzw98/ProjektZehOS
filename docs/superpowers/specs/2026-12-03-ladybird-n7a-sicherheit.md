# Ladybird N7-A5: Sicherheitsgrenzen des LibJS-JIT

Stand: 3. Dezember 2026. Der Bericht bewertet das Schutzmodell und die vorhandenen Belege für Peters Entscheidung zur JIT-Vorgabe. Die verbindlichen Abnahmekriterien stehen im [N7-A-Plan](../plans/2026-12-02-ladybird-n7a-jit.md).

## Speicherschutz

W^X gilt im ZehOS-Kernel je virtueller Abbildung. `mmap` und `mprotect` mit `PROT_WRITE|PROT_EXEC` liefern `-ENOMEM`. Der ELF-Lader weist schreib- und ausführbare Segmente ab. LibJS hält seinen Code in anonymen RX-Abbildungen und schaltet die betroffenen Seiten zum Schreiben per `mprotect` auf RW und danach wieder auf RX. Die Kernelregel greift auch für JIT-Code. Bei jedem Rechtewechsel invalidiert der Kernel die TLB-Einträge auf den CPUs, die die Seitentabelle geladen haben. Die ABI dokumentiert auch den NX-Fehler als `SIGSEGV` mit `SEGV_ACCERR`. [Linux-ABI und N7-A1-Probe](../../LINUX_ABI.md#wx-und-ausführbarer-speicher-n7-a1)

Eine `memfd` kann dieselben physischen Frames in zwei `MAP_SHARED`-Abbildungen gleichzeitig als RW und RX bereitstellen. `memfd-dual` bestätigt dieses Verhalten. Der JIT verwendet für seinen Code den Wechsel einer einzelnen Abbildung. Peter hat am 3. Dezember beide Varianten für den Arbeitsstand vorläufig erlaubt. Über eine dauerhafte Einschränkung ausführbarer Doppelabbildungen entscheidet er separat. Dabei sind die Anforderungen an geteilte Puffer und deren Verwendung durch Browserdienste zu berücksichtigen. [Offene Fragen an Peter](../plans/2026-12-02-ladybird-n7-plan.md#offene-fragen-an-peter)

Der optionale Schutzschlüsselpfad von LibJS bildet Code RWX ab und steuert den Datenzugriff über ein Register je Thread. Das verletzt die W^X-Regel für Seiteneinträge und ist für ZehOS verworfen. Patch 0009 beschränkt diesen Pfad auf glibc. Im ZehOS-ABI liefern `pkey_alloc` und `pkey_mprotect` `-ENOSYS`, und `/proc/self/task` fehlt. A0 dokumentiert beide unabhängigen Gründe, unter denen LibJS auf `mprotect` zurückfällt. [N7-A0](2026-12-03-ladybird-n7a-jit-befund.md) · [Patch 0009](../../../pkgs/ladybird/patches/0009-use-protection-keys-only-with-glibc.patch)

## Befunde aus dem Gast

| Prüfung | Beobachtung |
| --- | --- |
| A1-Gastmatrix, QEMU auf MSI | KVM mit einer und vier vCPUs je 10/10, TCG mit einer und vier vCPUs je 3/3. Alle 26 Läufe melden `fehler=0` und Exit 0. |
| `cross-cpu`, RW → RX | A liest auf einer CPU während RW, B schaltet auf einer anderen CPU auf RX, A führt den Code aus. Unter KVM mit vier vCPUs erfüllten 9.996 bis 9.999 von 10.000 Runden je Lauf die `stale`-Bedingung. `falsch=0`, kein unerwartetes `SIGSEGV`. |
| `nx-flip`, RX → RW | Alle 260 Kindprozesse meldeten den erwarteten `SEGV_ACCERR`. In 126 Fällen meldete der Signalhandler eine andere CPU als die Messung vor `mprotect`. |
| A3-Integration `81275eacc` | Gestripptes `WebContent`: 104.665.648 Byte, 191.952 Byte unter 100 MiB. Zwei Paketstände aus dem integrierten Rezept waren bytegleich. Unter KVM mit vier vCPUs (Wiederholung nach einem Fehler im Hostparser) und TCG mit einer vCPU endeten `js` und der Headless-Hub mit Exit 0. `js` meldete in beiden Läufen `LIBJS_JIT=on`. Der Hub gab jeweils `JITSAMPLE` aus und protokollierte die JIT-Konfiguration auch im TCG-Lauf. |

`stale` zählt Runden, in denen A beim Lesen und Ausführen auf derselben CPU beobachtet wurde und B den Wechsel auf einer anderen CPU ausführte. In diesen Runden hätte ein alter NX-Eintrag den Aufruf verhindern können. Die Probe erfasst CPU-Nummern und das Ergebnis des Aufrufs. Sie liest keine TLB-Einträge aus. Die Zahl der möglichen Fälle und die Null bei `falsch` stützen die Wirksamkeit des Rechtewechsels in der getesteten Matrix. [A1-Protokolle](../../belege/n7-a1/README.md)

Der A3-Starttest belegt Paketgröße, Start und Laufzeitkonfiguration. Ob die Probe tatsächlich übersetzt wurde und ob der JIT bei realer Last schneller ist, bleibt mit diesen Läufen offen. Die Paketabnahme dokumentiert außerdem die früheren getrennten Größen- und Startmessungen. [Ladybird-Paketabnahme](../../../pkgs/ladybird/ABNAHME.md)

## Restrisiken und Entscheidung

Fremdes JavaScript kann LibJS zur Erzeugung von Maschinencode im Ring 3 des WebContent-Prozesses veranlassen. ZehOS setzt die Grenze über Benutzerrechte, NX und Prozessadressräume. Ladybird läuft derzeit mit `--disable-sandbox`. Ein Fehler im JIT, der native Codeausführung erlaubt, kann damit die vollen Rechte des WebContent-Prozesses erreichen. Der JIT vergrößert die Angriffsfläche gegenüber dem Interpreter um Compiler und Codegenerierung.

Kernel und Programm verwenden gemeinsame Seitentabellen. Auf betroffenen Intel-CPUs bleibt damit das Meltdown-Risiko. ASLR und seccomp fehlen im beschriebenen Linux-Pfad. Ohne ASLR bleiben Prozessadressen vorhersehbarer, was bei nativen Fehlern im JIT zusätzlich ins Gewicht fällt. Ohne seccomp gelten für WebContent die regulären Systemaufrufrechte des Prozesses. [Sicherheitsmodell nativer Pakete](2026-11-24-native-pakete-design.md#9-sicherheit)

**Empfehlung für Peter:** Den JIT in der regulären Paketvorgabe ausgeschaltet lassen, bis die ausstehenden Gastmessungen vorliegen und Peter über die Vorgabe entschieden hat. Das reguläre Rezept baut mit `ZEHOS_JS_JIT=0` und enthält den Interpreter. Das A3-Testpaket `0.0.0-r2` ist mit JIT gebaut und startet mit `LIBJS_JIT=on`. Dort lässt sich der JIT zur Laufzeit mit `LIBJS_JIT=off` in der Paketumgebung abschalten. [Build-Rezept](../../../pkgs/ladybird/build-headless.sh)

Die A1-Matrix liegt vor. Offen bleiben die JIT-Sortierprobe mit gleicher Ausgabe wie unter Linux (KVM mit einer und vier vCPUs je 10/10, TCG 3/3), der A4-Leistungsvergleich und Peters Entscheidung. Während des N6-Z-Torlaufs wurde für diesen Bericht kein neuer Bau und kein neuer Gastlauf angesetzt. [Abnahme laut N7-A-Plan](../plans/2026-12-02-ladybird-n7a-jit.md#n7-a5-sicherheitsgrenzen-und-abnahme-opus-prüfung)
