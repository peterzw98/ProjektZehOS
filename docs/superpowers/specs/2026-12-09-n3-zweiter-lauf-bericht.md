# Bericht N3: zwei Linux-Läufe gleichzeitig

Paket N3, Issue #1119, [Versuchsprotokoll](../plans/2026-12-09-pakete-ap-n3-zweiter-lauf.md). Der Versuch liegt auf `experiment/n3-zweiter-lauf`
und wird **nie** gemergt; dieser Bericht ist der Eingang für L1.

## Kurz

- Zwei Läufe nebeneinander tragen. In keinem Lauf hielt der Kernel an; Systemaufrufe, Seitenfehler, Abstürze, `fork`, Strg+C, Fenster, Ton und
  Netz trafen immer den richtigen Lauf.
- Mit dem kleinsten Eingriff allein (Zähler statt `busy`, zwei Plätze statt `current`) geht es **nicht**: Der zweite Start scheitert an `dataHold`
  und gibt dabei die Haltung des ersten frei. Danach hängt `disk unmount` `/data` unter dem laufenden Programm aus.
- Es brechen drei Dinge, die das Protokoll nennt (V1 mit V5, V7 bei Speicher und bei Threads), und zwei, die dort fehlen: **Dateisperren und
  Lese-Cache gelten nur je Lauf**. Zwei Läufe auf derselben Wurzel sperren sich nicht gegenseitig, und `mmap` liefert veralteten Inhalt.

## Aufbau

| | |
| --- | --- |
| Basis | `feature/laufschicht` @ `2ab38068d` (nach L0), Cosmos `3.0.97-zehos.6-smp.24` |
| Bau | nativ, Release, `-warnaserror`, `-p:ZehOSLinuxRun=true -p:ZehOSTwoRunsProbe=true`; 0 Warnungen |
| Variante `base` | nur der Eingriff aus Schritt 2 |
| Variante `hold` | dazu `-p:ZehOSTwoRunsHold=true`: eine `/data`-Lease je Lauf (Schritt 5, Punkt V5) |
| Gast | QEMU/KVM, `q35`, `qemu64`, 512 MiB (L8: 2 GiB), frische FAT-Platte je Lauf |
| Programme | `experiments/TwoRuns/tick.c` (musl, statisch) mit einer Betriebsart je Frage; Treiber `experiments/TwoRuns/guest.py` |

Nach jedem Lauf startet der Treiber ein drittes Programm in einem neuen Terminal und prüft so, ob der Kernel noch arbeitet.

## Annahmen V1 bis V12

| Nr. | Ergebnis | Symptom | Läufe |
| --- | --- | --- | --- |
| V1 `busy` | bricht ohne V5 | Der Zähler selbst trägt. `FreeBusy` gibt aber ohne Besitzer frei: Ein gescheiterter Start räumt Zustand des anderen Laufs ab. | L1, L9 (`base`) |
| V2 `current` | hält mit zwei Plätzen | Die Suche über den Scheduler-Thread ordnete alle beobachteten Aufrufe und Fehler richtig zu; ob der Ersatz „sonst der erste Platz“ je griff, wurde nicht gezählt. | L1 bis L6 |
| V3 Handler in `UserMode` | hält | Ein Zugriff auf Adresse 0 beendet nur den eigenen Lauf (`signal 11`), der andere tickt weiter. | L3, L3b, L6 |
| V4 `finishedHome` | unklar | Mit einem Konto waren beide Dateien danach sichtbar. Enden zwei Läufe **verschiedener** Konten vor der nächsten Abfrage, überschreibt der zweite den ersten (nur im Code gelesen). | L10 |
| V5 `dataHold` | **bricht** | `base`: zweiter Start abgewiesen, danach `DataHeld` = false bei laufendem Programm; `disk unmount` gelingt, der Desktop zeigt „Konten gesperrt“, das Programm endet mit `signal 2`. `hold`: behoben. | L1, L9 |
| V6 `Pid = 1` | hält | Beide Läufe haben PID 1 und dieselben Kind-PIDs. `kill` und `wait` blieben in 25 Runden je Lauf im eigenen Lauf. | L6 |
| V7 Speicher | **bricht** (Fairness) | Die Reserve hält, der Kernel bleibt heil. Das Opfer kommt aber nur aus dem anfordernden Lauf: Ein Kind mit 45 MiB stirbt, während der andere Lauf ruhend 320 MiB behält. | L7, L7b bis L7d |
| V7 Threads | **bricht** | 416 Plätze gelten je Lauf. Zusammen füllen zwei Läufe das Register (512), die Kernel-Reserve von 96 ist weg: `Thread registry full`, `clone` und `fork` melden `EAGAIN`. | L8 |
| V8 Ton | hält | 440 Hz und 660 Hz gleichzeitig in der Aufnahme, jeder mit voller Amplitude. | L11 |
| V9 Netz | hält | Je 20 Verbindungen mit richtigem Echo, DNS in beiden Läufen, `127.0.0.1:5555` in beiden gebunden (Loopback je Lauf). | L12 |
| V10 Fenster | hält | Zwei Rechner: „42“ im zweiten, „7“ im ersten. Schließen des ersten beendet nur dessen Lauf. | L4, L5 |
| V11 Paketbindung | hält | Upgrade bei zwei laufenden Nutzern: Beide lesen danach noch `text r1`, ein neuer Start bekommt r2. | L13 |
| V12 CPU-Menge | hält | Beide Läufe melden dieselbe Menge (3 von 4 CPUs, bei `--smp 1` die eine), je vier rechnende Threads verteilen sich. | L3b |

## Läufe L1 bis L14

Variante `hold`, soweit nichts anderes dabeisteht.

| Nr. | `--smp 4` | `--smp 1` |
| --- | --- | --- |
| L1 zwei `tick` | beide laufen, Ausgabe im richtigen Terminal | ebenso; `base`: zweiter Start abgewiesen, `/data` ungeschützt |
| L2 Strg+C im ersten | `signal 2`, der andere läuft zu Ende | ebenso |
| L2b Strg+C im zweiten, dritter Start | Platz wird wieder belegt, alle enden richtig | ebenso |
| L3 Absturz im zweiten (zweimal) | nur der eigene Lauf endet | ebenso |
| L3b zweimal vier rechnende Threads | beide enden mit 0 | beide enden mit 0; solange beide rechnen, bekommt jeder etwa die Hälfte |
| L4 Rechner und `tick` | beide laufen | ebenso |
| L5 zwei Fenster | Eingabe und Schließen richtig zugeordnet | ebenso |
| L6 `fork`, `kill`, `wait` | 2 × 25 Runden ohne Fehler | ebenso |
| L7 Speicher, je ein Prozess | erster Lauf endet bei 208 MiB, der zweite wächst bis 352 MiB | umgekehrt: der zweite endet bei 144 MiB, der erste wächst bis 368 MiB |
| L7b Speicher, je ein Kind | beide Kinder enden (223 und 142 MiB) | nicht vorgesehen |
| L7c Speicherfresser neben `tick` | `tick` bleibt unberührt | nicht vorgesehen |
| L7d ruhender großer Lauf, kleiner Anforderer | der kleine verliert sein Kind bei 45 MiB | ebenso, das Kind endet bei 49 MiB |
| L8 je 400 Threads | Register voll, erster 400, zweiter 84 Threads | Register voll, erster 400, zweiter 86 Threads |
| L9 `disk unmount`, `shutdown` | abgelehnt, auch nachdem ein Lauf geendet hat; `base`: Aushängen gelingt | abgelehnt, auch nachdem ein Lauf geendet hat (`base` hier nicht gefahren) |
| L10 `capability=files` zweimal | beide Dateien vollständig geschrieben und für das Konto sichtbar; seriell nur eine Zuordnungszeile (1 Eintrag) | ebenso |
| L11 Ton | beide Töne gemischt | ebenso |
| L12 Netz | 2 × 20 Verbindungen richtig | ebenso |
| L13 Upgrade unter zwei Läufen | beide behalten r1 | ebenso |
| L14 C#-Programm aus N1 | ausgelassen: Auf dieser Basis fehlt `mlock`, das Programm endet schon allein mit 255 (N1, PR #1133; läuft erst mit dem Experiment-Kernel von dort). V12 prüft L3b; nachholen, sobald `mlock` und `membarrier` im Kernel sind. | ebenso |
| L15 gemeinsame Wurzel (Zusatz) | Sperren wirken nicht, `mmap` veraltet | ebenso |

## Neu gefundene Annahmen

| Nr. | Stelle | Annahme | Beleg |
| --- | --- | --- | --- |
| A1 | `LinuxOpenFiles` (Sperrtabelle) | `flock` und `fcntl` gelten je Lauf | L15: beide Läufe bekommen dieselbe exklusive Sperre auf `/sperre` |
| A2 | `LinuxReadCache` | „Nicht gesehen werden Änderungen außerhalb des Laufs“ | L15: `pread` liest 7 bis 13, `mmap` derselben Datei bleibt bei 6 |
| A3 | `LinuxOom.cs`, `dyingVictim` | statisch, „Ein Lauf zur Zeit“: Ein Lauf kann bis zu 5 s auf das Opfer des anderen warten | nur gelesen |
| A4 | `LinuxOom.cs`, `ReclaimFromRun` | sucht ab `RunRoot()`, also nur im eigenen Lauf | L7d |
| A5 | `SaveFileStore` | Zwei Läufe desselben Pakets puffern `/save` getrennt bis zum Schließen; der letzte gewinnt | nur gelesen |
| A6 | `Start.cs`, `finally` mit `FreeBusy` | Jeder Startfehler gibt Zustand frei, ohne zu prüfen, wem er gehört | L1, L9 (`base`) |
| A7 | Befehl `lbprobe` (Testbau) | liest `current` direkt | nur gelesen |

A1 und A2 können Daten zerstören, sobald zwei Läufe dieselbe Datei beschreiben, etwa zwei SQLite-Nutzer im selben Home.

## Vorschlag für L1

1. **L1a** führt den Lauf als Besitzer ein: Lease, Platz und Home hängen am Lauf, und ein gescheiterter Start gibt nur Eigenes frei (A6).
2. **L1b** direkt danach, am besten im selben Schritt wie L1a: V5 und V4. Ohne V5 ist der Mehrfachlauf gefährlich, nicht nur unvollständig.
3. **Neues Paket** für A1, A2 und A5: Sperrtabelle und Cache-Gültigkeit über alle Läufe, die dieselbe Platte sehen. Bis dahin sollte L1a einen zweiten
   Lauf auf derselben Wurzel oder mit demselben `/save` ablehnen.
4. **L1c**: Threadplätze aus einem gemeinsamen Vorrat statt 416 je Lauf; Opferwahl über alle Läufe; `dyingVictim` je Lauf oder mit Besitzer (A3, A4).
5. **L1d, L1e, L1f** brauchen nach diesem Versuch vor allem Tests. Fenster, Ton und Netz trennten die Läufe schon richtig.

Ein **Cosmos-Patch** war für keinen Punkt nötig. Für L1c genügt ein gemeinsamer Vorrat innerhalb der 512 Einträge; ein größeres Register bräuchte einen.

## Grenzen

- Je Zelle ein Lauf (L1, L4, L5 und L7 nach Korrekturen am Treiber mehrfach). Seltene Wettläufe deckt das nicht ab.
- Nicht geprüft: VMware, echte Hardware, TCG, Root-Profil (ext2), zwei verschiedene Konten (V4), zwei Läufe mit `/save` (A5), Ladybird neben einem
  zweiten Programm, mehr als zwei Läufe.
- L5 nutzte zweimal dasselbe Paket (Rechner), nicht zwei verschiedene.

## Anhang: Eingriff

Zur Einordnung, nicht zur Übernahme. Stand `experiment/n3-zweiter-lauf` @ `ac99183b0`, nur `ProjektZeh/`:

```diff
diff --git a/ProjektZeh/ProjektZeh.csproj b/ProjektZeh/ProjektZeh.csproj
index 0bb4306ae..89828050d 100644
--- a/ProjektZeh/ProjektZeh.csproj
+++ b/ProjektZeh/ProjektZeh.csproj
@@ -66,6 +66,9 @@
     <DefineConstants Condition="'$(ZehOSLinuxRunProbe)' == 'true' and '$(ZehOSLinuxRunSmp)' == 'true'">$(DefineConstants);ZEHOS_LINUX_RUN_SMP</DefineConstants>
     <!-- N4-Z: Probe wie mit zehos.linuxsmp=0 (Opt-out; seit N4-Z ist 1 die Vorgabe), test-linux-all.py mit linuxsmp 0. -->
     <DefineConstants Condition="'$(ZehOSLinuxRunProbe)' == 'true' and '$(ZehOSLinuxRunSmp)' == 'false'">$(DefineConstants);ZEHOS_LINUX_RUN_NO_SMP</DefineConstants>
+    <!-- N3 (Wegwerf-Versuch, nie mergen): zwei Linux-Laeufe zugleich; ZehOSTwoRunsHold=true zaehlt zusaetzlich die Haltung von /data. -->
+    <DefineConstants Condition="'$(ZehOSTwoRunsProbe)' == 'true'">$(DefineConstants);ZEHOS_TWO_RUNS_PROBE</DefineConstants>
+    <DefineConstants Condition="'$(ZehOSTwoRunsProbe)' == 'true' and '$(ZehOSTwoRunsHold)' == 'true'">$(DefineConstants);ZEHOS_TWO_RUNS_HOLD</DefineConstants>
     <DefineConstants Condition="'$(ZehOSSimdProbe)' == 'true'">$(DefineConstants);ZEHOS_SIMD_PROBE</DefineConstants>
     <DefineConstants Condition="'$(ZehOSStorageProbe)' == 'true'">$(DefineConstants);ZEHOS_STORAGE_PROBE</DefineConstants>
     <DefineConstants Condition="'$(ZehOSStorageRootProbe)' == 'true'">$(DefineConstants);ZEHOS_STORAGE_ROOT_PROBE</DefineConstants>
diff --git a/ProjektZeh/Runtime/CosmosLinuxRun.Handlers.cs b/ProjektZeh/Runtime/CosmosLinuxRun.Handlers.cs
index 893d03ef6..a59b64acf 100644
--- a/ProjektZeh/Runtime/CosmosLinuxRun.Handlers.cs
+++ b/ProjektZeh/Runtime/CosmosLinuxRun.Handlers.cs
@@ -162,7 +162,11 @@ internal static unsafe partial class CosmosLinuxRun
     [UnmanagedCallersOnly]
     private static void OnSyscall(UserFrame* frame)
     {
+#if ZEHOS_TWO_RUNS_PROBE
+        Running? run = FindRun();
+#else
         Running? run = Volatile.Read(ref current);
+#endif
         Bridge? me = run == null ? null : CurrentBridge(run);
         if (run == null || me == null)
         {
@@ -267,7 +271,11 @@ internal static unsafe partial class CosmosLinuxRun
     [UnmanagedCallersOnly]
     private static void OnReturnWork(UserFrame* frame)
     {
+#if ZEHOS_TWO_RUNS_PROBE
+        Running? run = FindRun();
+#else
         Running? run = Volatile.Read(ref current);
+#endif
         Bridge? me = run == null ? null : CurrentBridge(run);

         // Ein Kindthread vor seinem ersten Aufruf steht mit genullten Registern auf dem syscall des Elternthreads (Bridge.Pending): kein
@@ -754,7 +762,11 @@ internal static unsafe partial class CosmosLinuxRun
     [UnmanagedCallersOnly]
     private static int OnFault(UserFrame* frame, ulong vector, ulong error, ulong address)
     {
+#if ZEHOS_TWO_RUNS_PROBE
+        Running? run = FindRun();
+#else
         Running? run = Volatile.Read(ref current);
+#endif
         Bridge? me = run == null ? null : CurrentBridge(run);
         if (run == null || me == null)
         {
diff --git a/ProjektZeh/Runtime/CosmosLinuxRun.Start.cs b/ProjektZeh/Runtime/CosmosLinuxRun.Start.cs
index 3aba4babb..5d044720d 100644
--- a/ProjektZeh/Runtime/CosmosLinuxRun.Start.cs
+++ b/ProjektZeh/Runtime/CosmosLinuxRun.Start.cs
@@ -230,7 +230,11 @@ internal static unsafe partial class CosmosLinuxRun
             return ResultErr.CreateFailure(ResultCode.Failure, "run: in dieser Sitzung läuft schon ein Programm");
         }

+#if ZEHOS_TWO_RUNS_PROBE
+        if (!TryBusy())
+#else
         if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
+#endif
         {
             Serial("LINUXRUN REFUSED busy");
             return ResultErr.CreateFailure(ResultCode.Failure, "run: es läuft schon ein Programm");
@@ -308,7 +312,11 @@ internal static unsafe partial class CosmosLinuxRun
             return ResultErr.CreateFailure(ResultCode.Failure, "run: in dieser Sitzung läuft schon ein Programm");
         }

+#if ZEHOS_TWO_RUNS_PROBE
+        if (!TryBusy())
+#else
         if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
+#endif
         {
             Serial("LINUXRUN REFUSED busy");
             return ResultErr.CreateFailure(ResultCode.Failure, "run: es läuft schon ein Programm");
@@ -454,7 +462,11 @@ internal static unsafe partial class CosmosLinuxRun
     /// </summary>
     public static string? StartFromMenu(ProjektZeh.Packages.PackageService2 packages, string packageId, IZehosWindowHost windows, UserSession caller)
     {
+#if ZEHOS_TWO_RUNS_PROBE
+        if (!TryBusy())
+#else
         if (Interlocked.CompareExchange(ref busy, 1, 0) != 0)
+#endif
         {
             Serial("LINUXRUN REFUSED busy");
             return "Es laeuft schon ein Programm; zuerst beenden.";
@@ -662,6 +674,10 @@ internal static unsafe partial class CosmosLinuxRun
         }
     }

+#if ZEHOS_TWO_RUNS_PROBE
+    private static bool DisposeLease(IDisposable? lease) { lease?.Dispose(); return true; }
+#endif
+
     /// <summary>Lädt und startet das Programm und wartet auf sein Ende, höchstens <paramref name="timeoutSeconds"/> Sekunden.</summary>
     /// <param name="root">Prozesswurzel (Kernelpfad, wird bei Bedarf angelegt) oder null für ein leeres Dateisystem im Arbeitsspeicher.</param>
     /// <param name="cwd">Arbeitsverzeichnis im Prozess (absolut, wird angelegt) oder null für "/".</param>
@@ -670,7 +686,11 @@ internal static unsafe partial class CosmosLinuxRun
         HomeGrant? home = null, SavePlan? save = null)
     {
         // Run übernimmt die Bindung immer, auch wenn schon ein Programm läuft (Review B2, P2): Der Aufrufer hat sie abgegeben.
+#if ZEHOS_TWO_RUNS_PROBE
+        if (!TryBusy() && DisposeLease(lease))
+#else
         if (!LinuxRunGate.TryEnter(ref busy, lease))
+#endif
         {
             return new Outcome(false, string.Empty, "es läuft schon ein Programm");
         }
@@ -848,7 +868,11 @@ internal static unsafe partial class CosmosLinuxRun

             table.BindToCurrentThread();
             bound = true;
+#if ZEHOS_TWO_RUNS_PROBE
+            SetRun(run);
+#else
             Volatile.Write(ref current, run);
+#endif

             // Gegenstück zur Sperre in Run: Thread schreiben, dann Cancelled lesen. Sah Run den Thread noch nicht, sieht dieser
             // Thread hier das Zeitlimit und betritt den Ring 3 nicht.
@@ -874,7 +898,11 @@ internal static unsafe partial class CosmosLinuxRun

             // Erst wenn kein anderer Thread mehr im Ring 3 oder im Kernel auf dem Adressraum arbeitet, darf er weg.
             WaitForThreads(run, process, main);
+#if ZEHOS_TWO_RUNS_PROBE
+            ClearRun(run);
+#else
             Volatile.Write(ref current, null);
+#endif
             if (bound)
             {
                 UserPageTable.UnbindCurrentThread();
diff --git a/ProjektZeh/Runtime/CosmosLinuxRun.cs b/ProjektZeh/Runtime/CosmosLinuxRun.cs
index 29ec772ff..949720355 100644
--- a/ProjektZeh/Runtime/CosmosLinuxRun.cs
+++ b/ProjektZeh/Runtime/CosmosLinuxRun.cs
@@ -73,22 +73,103 @@ internal static unsafe partial class CosmosLinuxRun
     private static readonly LinuxDataHold dataHold = new();

     /// <summary>Ob ein Lauf /data hält (für die Energieaktion im Root-Profil, die nicht über <see cref="AppStorageGate.TryBlock"/> geht).</summary>
+#if ZEHOS_TWO_RUNS_HOLD
+    internal static bool DataHeld { get { lock (holds) { return holds.Count > 0; } } }
+#else
     internal static bool DataHeld => dataHold.Held;
+#endif

     /// <summary>false, wenn /data gerade gesperrt ist (Aushängen, Migration). Nur mit belegtem busy rufen.</summary>
+#if ZEHOS_TWO_RUNS_HOLD
+    // N3 Schritt 5 (V5): eine Lease je Lauf statt eines Platzes.
+    private static readonly System.Collections.Generic.List<IDisposable> holds = new();
+
+    private static bool TryHoldData()
+    {
+        IDisposable? hold = AppStorageGate.TryBeginWrite("Linux-Programm");
+        if (hold == null) return false;
+        lock (holds) { holds.Add(hold); }
+        return true;
+    }
+
+    // Nach dem Herunterzaehlen von busy: nie mehr Leases als Laeufe. Ein gescheiterter Start gibt so nicht die des anderen frei.
+    private static void ReleaseDataHold()
+    {
+        IDisposable? extra = null;
+        lock (holds)
+        {
+            if (holds.Count > Volatile.Read(ref busy)) { extra = holds[^1]; holds.RemoveAt(holds.Count - 1); }
+        }
+        extra?.Dispose();
+    }
+#else
     private static bool TryHoldData() => dataHold.TryTake(() => AppStorageGate.TryBeginWrite("Linux-Programm"));

     private static void ReleaseDataHold() => dataHold.Release();
+#endif

     // Erst /data freigeben, dann busy: Der naechste Lauf darf beim Start nicht an der noch gehaltenen Sperre scheitern.
     private static void FreeBusy()
     {
+#if ZEHOS_TWO_RUNS_HOLD
+        int left = Interlocked.Decrement(ref busy);
+        ReleaseDataHold();
+        Serial("TWORUNS free busy=" + left + " held=" + DataHeld);
+#elif ZEHOS_TWO_RUNS_PROBE
+        ReleaseDataHold(); // V5 unveraendert: gibt den einen Platz frei, auch wenn er dem anderen Lauf gehoert
+        Serial("TWORUNS free busy=" + Interlocked.Decrement(ref busy) + " held=" + DataHeld);
+#else
         ReleaseDataHold();
         Volatile.Write(ref busy, 0);
+#endif
     }

     // Das laufende Programm; die Handler finden es über den Thread, auf dem sie laufen.
+#if ZEHOS_TWO_RUNS_PROBE
+    // N3: zwei Plaetze; der Lauf ist der, zu dem der laufende Scheduler-Thread gehoert, sonst der erste Platz.
+    private static readonly Running?[] currents = new Running?[2];
+
+    private static Running? FindRun()
+    {
+        for (int i = 0; i < currents.Length; i++)
+        {
+            Running? run = Volatile.Read(ref currents[i]);
+            if (run != null && CurrentBridge(run) != null) return run;
+        }
+
+        return Volatile.Read(ref currents[0]);
+    }
+
+    private static void SetRun(Running run)
+    {
+        int slot = Interlocked.CompareExchange(ref currents[0], run, null) == null ? 0
+            : Interlocked.CompareExchange(ref currents[1], run, null) == null ? 1 : -1;
+        Serial("TWORUNS set slot=" + slot + " exe=" + run.ExePath);
+    }
+
+    private static void ClearRun(Running run)
+    {
+        for (int i = 0; i < currents.Length; i++)
+        {
+            if (ReferenceEquals(Interlocked.CompareExchange(ref currents[i], null, run), run)) Serial("TWORUNS clear slot=" + i);
+        }
+    }
+
+    private static bool TryBusy()
+    {
+        int seen = Volatile.Read(ref busy);
+        while (seen < currents.Length)
+        {
+            int was = Interlocked.CompareExchange(ref busy, seen + 1, seen);
+            if (was == seen) return true;
+            seen = was;
+        }
+
+        return false;
+    }
+#else
     private static Running? current;
+#endif

     private sealed class Running
     {
@@ -274,7 +355,11 @@ internal static unsafe partial class CosmosLinuxRun

     private static Running? Current()
     {
+#if ZEHOS_TWO_RUNS_PROBE
+        Running? run = FindRun();
+#else
         Running? run = Volatile.Read(ref current);
+#endif
         return run != null && CurrentBridge(run) != null ? run : null;
     }

```
