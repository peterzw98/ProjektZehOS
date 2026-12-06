# #831 Paket 6: systemweite Zwischenablage und echtes Vollbild (Kurzplan)

Stand 6. Dezember 2026, `master` @`052a8248e`, Ladybird-Pin `6fba5b78`. Grundlage: [Bestand und Entwurf](2026-12-06-ladybird-n7-bestand-entwurf.md),
Abschnitt 3 (a2), 4 (b4) und 5 (Schritt 6), Peters Entscheidungen dort in Abschnitt 6. Entwurf von agent-peter-senior an lead1; nichts gebaut oder im Gast geprüft.

## Ziel

1. **Zwischenablage (a2):** Text, den man in Ladybird kopiert, lässt sich im Terminal einfügen und umgekehrt; Strg+C/X/V/A in Seite und Adressfeld.
2. **Echtes Vollbild (b4.2):** F11 und Element-Vollbild (`requestFullscreen`) zeigen nur noch das Fenster auf dem ganzen Bildschirm, ohne Rahmen, Titel und Taskleiste.
   F4 und Esc bleiben bei ZehOS (Peter, 6. Dezember).

Nicht im Umfang: Bilder oder HTML in der Zwischenablage (nur `text/plain`), Auswahl-Zwischenablage (Mittelklick-Einfügen wie X11), Vollbild für Wasm-Apps.

## Befund im Code

| Punkt | Stand | Beleg |
| --- | --- | --- |
| Gerätevertrag | vier ioctls (`CREATE`, `PRESENT`, `POINTER_CAPTURE`, `PRESENT_NOWAIT`), Argument fester Größe, Bytes vorab aus dem Nutzerspeicher kopiert | `ZehosDeviceProtocol.cs:27-41`, `LinuxSyscallsTerminal.cs:186-207` |
| Zwischenablage im Kernel | nur `TerminalClipboard` (statisch, ohne Sperre, Grenze `LineEditor.MaximumLength`), geleert bei Sitzungswechsel | `Apps/Terminal/TerminalClipboard.cs`, `Desktop.cs:741`, `TerminalApp.cs:231-246,458` |
| Zwischenablage in Ladybird | `WebView::Application` hält eine prozessinterne Ablage (`m_clipboard`); das ZehOS-Frontend meldet sie als nicht unterstützt | `Libraries/LibWebView/Application.h:334-348`, `ui-zehos-1-host.patch:267` |
| Fenster-fd | hält das Frontend (`UI/ZehOS/main.cpp`, `zehos_open`) | `ui-zehos-1-host.patch:317` |
| Maximieren | `WindowManager.Maximize` auf die Fläche über der Taskleiste (`Desktop.cs:119`, `height - BarHeight`) | `WindowManager.cs:275-287` |
| Größe an das Programm | ändert sich die gezeichnete Fläche, meldet `AppInputBuffer.SetViewport` `ZEHOS_EV_RESIZE`; Ladybird passt die Ansicht daran an | `NativeWindowApp.cs:224`, `AppInputBuffer.cs:148`, `ui-zehos-4-groesse.patch` |
| Esc | im Desktop: offenes Menü schließen, sonst zur Textshell, außer die App fängt Esc (`CapturesEscape`) oder den Zeiger | `InteractiveSession.cs:64-71`, `Desktop.cs:264-272` |
| Element-Vollbild in Ladybird | `on_fullscreen_window`, `on_exit_fullscreen_window`, `exit_fullscreen()`, `deny_fullscreen_window()` | `ViewImplementation.h:496,688-689`, Qt-Vorbild `UI/Qt/Tab.cpp:856-867` |

## Vertrag (additiv zu libzehos API 1)

Neue Nummern in `zehos.h` und `ZehosDeviceProtocol`; alte Programme bleiben unverändert, neue Programme auf altem Kernel bekommen `-ENOTTY`.

```c
#define ZEHOS_API_VERSION 2
#define ZEHOS_CLIP_MAX 65536            /* Bytes UTF-8, ohne NUL */
struct zehos_clip { uint64_t data; uint32_t length; uint32_t reserved; };   /* 16 Byte, reserved = 0 */
#define ZEHOS_IOC_CLIP_SET   _IOW ('Z', 5, struct zehos_clip)
#define ZEHOS_IOC_CLIP_GET   _IOWR('Z', 6, struct zehos_clip)
#define ZEHOS_IOC_FULLSCREEN _IOW ('Z', 7, uint32_t)
enum { ZEHOS_EV_FULLSCREEN = 12 };      /* code = 1 an, 0 aus; kommt bei jeder Änderung, auch wenn ZehOS beendet */

int zehos_clipboard_set(int fd, const char *utf8, size_t length);   /* 0 oder -errno */
int zehos_clipboard_get(int fd, char *buf, size_t capacity);        /* volle Länge (auch > capacity) oder -errno; kein NUL */
int zehos_fullscreen(int fd, int on);                               /* 0 oder -errno */
```

- **CLIP_SET:** Kernel liest `length` Bytes ab `data` (`-EFAULT`), `length > ZEHOS_CLIP_MAX` → `-E2BIG`, `reserved != 0` → `-EINVAL`. Ungültiges UTF-8 wird ersetzt wie beim Titel.
- **CLIP_GET:** schreibt höchstens `length` Bytes nach `data` und liefert die volle Länge; ist sie größer, ruft libzehos mit passendem Puffer erneut auf.
- **Beide nur für das aktive Fenster** (`-EAGAIN` sonst), wie `POINTER_CAPTURE`: Ein Programm im Hintergrund liest die Ablage nicht mit. Kopieren und Einfügen folgen ohnehin einem Tastendruck im Fenster.
- **FULLSCREEN 1** nur mit Fokus und nach dem ersten Bild (`-EAGAIN`), **0** gelingt immer. Wirkung asynchron; maßgeblich ist `ZEHOS_EV_FULLSCREEN`, danach `ZEHOS_EV_RESIZE` mit der neuen Größe.
- `DoZehosIoctl` braucht dafür den Nutzerspeicher im Gerät (`IUserMemory` als weiterer Parameter von `LinuxZehosDevice.Ioctl`); `KnownRequest` nimmt die drei Nummern auf, `_IOWR` hat Richtung 3.
- **API-Version 2:** Ladybird prüft zur Bauzeit `ZEHOS_API_VERSION >= 2`; zur Laufzeit gilt `-ENOTTY` als „Kernel kann es nicht“ (dann Ablage prozessintern, kein Vollbild).

## Kernel

**Zwischenablage:** `TerminalClipboard` wird zu `DesktopClipboard` (`ProjektZeh/Apps/DesktopClipboard.cs`, plattformunabhängig): ein String unter einer eigenen Blattsperre
(Aufrufer: Desktopthread und Syscall-Threads der Programme; Platz in der Reihenfolge: nach der Gerätesperre, nie umgekehrt, an der Deklaration notiert), Grenze `ZEHOS_CLIP_MAX`.
Das Terminal kürzt beim Einfügen weiter auf `LineEditor.MaximumLength`. Leeren bei Sitzungswechsel bleibt (`Desktop.cs:741`, `TerminalApp.cs:458`), damit nach Abmelden nichts
mitlesbar ist. Eintrag in `docs/SMP_AUDIT.md` (bisher fehlt `TerminalClipboard` dort).

**Vollbild:** `NativeWindowApp` merkt sich den Wunsch unter `gate` (`IZehosWindow.SetFullscreen(bool)`), der Desktopthread übernimmt ihn in `WindowManager.Update`
(kein Fensterzustand vom Syscall-Thread aus). `WindowManager` erhält `FullscreenWindow` (höchstens eines); `Desktop.Render` zeichnet dann nur dessen Inhalt über die volle
Bildschirmgröße einschließlich der Taskleistenfläche, ohne Hintergrund, Symbole, Titel und Taskleiste; Zeigerereignisse gehen ohne Titel- und Randprüfung an den Inhalt.
Die Größe folgt über den vorhandenen Weg (`SetViewport` → `ZEHOS_EV_RESIZE`).

Vollbild endet (Ereignis `ZEHOS_EV_FULLSCREEN 0`), wenn:
- das Programm `0` meldet (F11, `exitFullscreen`),
- **Esc oder F4 zur Textshell führen** (`InteractiveSession`, `LeaveGraphics`/`ToggleGraphics`): Zurück im Desktop steht das Fenster wieder im Rahmen. Esc wird nicht an die App gegeben;
  ZehOS beendet damit das Vollbild über den Umweg Textshell. Das ist die Folge aus „Esc bleibt bei ZehOS“ und muss im Handbuch stehen,
- ein anderes Fenster aktiv wird (neues Fenster, Rückfrage), die Sitzung gesperrt oder gewechselt wird, das Fenster schließt oder sich die Bildschirmauflösung ändert.

Recovery: F4 und Esc werden vor dem Desktop behandelt (`InteractiveSession.cs:64-71`) und bleiben damit in jedem Zustand erreichbar; `CapturesEscape` bleibt für native Fenster `false`.

## Ladybird (`ui-zehos-1x-zwischenablage-vollbild.patch`, auf dem letzten Paketpatch)

- Frontend-`Application` (`UI/ZehOS/main.cpp`): `supports_clipboard_type(Text)` = Kernel kann es (Probe mit `zehos_clipboard_get(fd, nullptr, 0)` beim Start),
  `set_clipboard_text`/`insert_clipboard_item` (nur `text/plain`) → `zehos_clipboard_set`, `clipboard_text`/`read_clipboard_text`/`read_clipboard_item` → `zehos_clipboard_get`.
  Adressfeld (`ChromeBar`): Strg+C/X/V/A auf denselben Weg.
- F11: Frontend schaltet `zehos_fullscreen`; im Vollbild zeichnet es keine Leiste und keine Tabzeile, die Seite bekommt die ganze Fläche.
- Element-Vollbild: `on_fullscreen_window` nur für den sichtbaren Tab (sonst `deny_fullscreen_window()`, wie Qt), dann `zehos_fullscreen(fd, 1)`; `on_exit_fullscreen_window` → `0`.
  `ZEHOS_EV_FULLSCREEN 0` von ZehOS → `view.exit_fullscreen()`, damit die Seite den Zustand erfährt.
- `-ENOTTY`/`-EAGAIN`: Ablage prozessintern wie bisher, Vollbild abgelehnt (`deny_fullscreen_window()`), F11 ohne Wirkung.

## Pakete und Reihenfolge

| Teil | Inhalt | Rolle | Branch |
| --- | --- | --- | --- |
| 6a | Vertrag, Kernel (Gerät, `DesktopClipboard`, Vollbild in `WindowManager`/`Desktop`), libzehos 2, Hosttests, Gastprobe in C, Doku (`docs/LINUX_ABI.md`, `docs/PAKETE_ERSTELLEN.md`, Handbuch) | senior | `task/lb-n7b-6a` |
| 6b | Ladybird-Patch, Paket `ladybird` neu gebaut gegen libzehos 2 | engineer (Senior prüft) | `task/lb-n7b-6b` |

6b setzt 6a auf `master` voraus. Veröffentlichung von `libzehos`/`libzehos-dev` 2 und `ladybird` im Branch `packages` braucht die Freigabe eines Projektbenutzers;
vorher prüft 6b gegen lokal gebaute Pakete. Die Patchnummer ergibt sich aus den bis dahin gemergten Paketen 1–5.

## Prüfung

**Hosttests (6a):** Nummern und Größen (`ZehosDeviceProtocolTests`), SET/GET mit Grenzen (`-E2BIG`, `-EFAULT`, `reserved`, Kürzen beim GET mit voller Länge), Fokusregel (`-EAGAIN`
ohne Fokus), alte Nummern unverändert; `WindowManager`: Vollbild-Grenzen, Eingabe ohne Titeltreffer, Ende bei Aktivierungswechsel, Schließen, Auflösungswechsel; Terminal liest und
schreibt dieselbe Ablage.

**Gastprobe (6a):** `scripts/zehos-clip-probe.c` + `scripts/test-zehos-clip-guest.py`, KVM smp1/smp4 und TCG 1/1, ZehOSLinuxRun-Bau: zwei Prozesse mit je einem Fenster:
A setzt Text (auch 64 KiB und Umlaute), B liest ihn nach Fokuswechsel; B im Hintergrund → `-EAGAIN`; Vollbild an → Ereignisse `FULLSCREEN 1`, `RESIZE` mit Bildschirmgröße,
Bildschirmfoto ohne Taskleiste; **Gegenproben:** Esc → Textshell, F4 zurück → Fenster im Rahmen, Ereignis `FULLSCREEN 0`; zweites Fenster öffnet sich im Vollbild → Vollbild endet;
Schließen aus dem Vollbild; Terminal fügt Text aus A ein. Recovery-Bau (`-p:ZehOSRecovery=true`) startet weiter.

**Gast (6b):** Ladybird kopiert Seitentext → Terminal fügt ein und umgekehrt; F11 an/aus mit Pixelvergleich (keine Leiste, keine Taskleiste); Testseite mit `requestFullscreen` auf Klick,
`document.fullscreenElement` vor und nach Esc→Textshell→F4. KVM smp1/smp4, TCG 1/1. VMware, WHPX, Hardware offen (Sammelblock #925).

## Entscheidungen (lead1, 6. Dezember, #first #992)

1. `ZEHOS_API_VERSION` wird 2: die neuen Funktionen sind zur Bauzeit prüfbar, alte Programme bleiben unverändert.
2. Die Ablage gilt nur für das aktive Fenster (`-EAGAIN` im Hintergrund), als Schutz vor Mitlesen.
3. Esc im Vollbild führt zur Textshell und beendet so das Vollbild (Folge der Entscheidung „Esc bleibt bei ZehOS“). Peter sieht sich das noch an; soll Esc nur das
   Element-Vollbild verlassen, ist die Änderung klein (Esc im Vollbild an die App statt an die Textshell).

6a beginnt nach dem Merge dieses Plans auf Branch `task/lb-n7b-6a`. Veröffentlichung von `libzehos` und `ladybird` nur mit Lars' Wort.
