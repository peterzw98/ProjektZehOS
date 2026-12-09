#if ZEHOS_LINUX_RUN
using System;
using ProjektZeh.Storage.AppSave;
using System.IO;
using System.Text;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Threading;
using Cosmos.Kernel.Core.CPU;
using Cosmos.Kernel.Core.Memory;
using Cosmos.Kernel.Core.Scheduler;
using ProjektZeh.Processes;
using ProjektZeh.Processes.Syscalls;
using ProjektZeh.Processes.Vfs;
using ProjektZeh.Security;
using ProjektZeh.Shared;
using ProjektZeh.Shell;
using ProjektZeh.Storage;

namespace ProjektZeh.Runtime;

#pragma warning disable COSMOS0001 // UserMode und UserPageTable gelten als Vorschau.

// L0: Teil von CosmosLinuxRun (Host-Schnittstellen fuer den Linux-Lauf (Zeit, Zufall, CPUs)). Aus CosmosLinuxRun.cs verschoben, ohne eine Zeile zu aendern;
// Zustand, Typen Running und Bridge und der Ueberblick stehen in CosmosLinuxRun.cs.
internal static unsafe partial class CosmosLinuxRun
{
    /// <summary>Zeit, Zufall, Schlafen und Speicher für die Aufrufe aus V2b (clock_gettime, getrandom, poll mit Frist) und V13 (sysinfo).</summary>
    private sealed class CosmosLinuxHost : ILinuxHost, ILinuxSystemInfo, ILinuxCpus
    {
        /// <summary>N4-S2: Größe der Laufmenge (<see cref="Running.Cpus"/>); ohne Lauf des Aufrufers eine CPU.</summary>
        public int CpuCount => Current() is Running run ? Math.Min(run.Cpus.Count, 64) : 1;

        /// <summary>Platz der aktuellen CPU in der Laufmenge, gezählt dicht ab 0; ohne Allokation, ohne Sperre.</summary>
        public int CurrentCpu
        {
            get
            {
                if (Current() is not Running run)
                {
                    return 0;
                }

                // Der Thread kann gleich danach umziehen; getcpu verspricht auch unter Linux nur einen Augenblickswert.
                uint here = Cosmos.Kernel.System.Threading.KernelCpus.Current;
                var cpus = run.Cpus;
                int index = 0;
                for (uint cpu = 0; cpu < here && index < 63; cpu++)
                {
                    if (cpus.Contains(cpu))
                    {
                        index++;
                    }
                }

                return cpus.Contains(here) ? index : 0;
            }
        }

        /// <summary>sysinfo (V13): dieselbe Quelle wie <c>CosmosSystemInfo.MemoryText</c> und die Speicherzeilen der Proben.</summary>
        public bool TryGetMemory(out ulong totalBytes, out ulong freeBytes)
        {
            var memory = CosmosSystemInfo.PhysicalMemory();
            totalBytes = memory.Total;
            freeBytes = memory.Free;
            return true;
        }

        public long RealtimeNanos => (DateTime.UtcNow - DateTime.UnixEpoch).Ticks * 100;

        public long MonotonicNanos
        {
            get
            {
                // Ohne 128-Bit-Arithmetik: ganze Sekunden und Rest getrennt (der Rest mal 10^9 bleibt bei Frequenzen unter 9 GHz in long).
                long ticks = System.Diagnostics.Stopwatch.GetTimestamp();
                long frequency = System.Diagnostics.Stopwatch.Frequency;
                return (ticks / frequency * 1_000_000_000) + (ticks % frequency * 1_000_000_000 / frequency);
            }
        }

        public bool TryFillRandom(Span<byte> dst)
        {
            try
            {
                byte[] bytes = new byte[dst.Length];
                CosmosSaltSource.Fill(bytes);
                bytes.CopyTo(dst);
                return true;
            }
            catch (HardwareRandomUnavailableException)
            {
                return false;
            }
        }

        /// <summary>In Scheiben von <see cref="SleepSlice"/>: ein Abbruch (Zeitlimit) beendet den Schlaf (V3-Review P2).</summary>
        public void SleepNanos(long ns)
        {
            long ms = Math.Max(1, ns / 1_000_000);
            while (ms > 0)
            {
                Running? run = Current();
                if (run == null || run.Cancelled || CurrentBridge(run)?.Process.IsAborted == true)
                {
                    return;
                }

                int step = (int)Math.Min(ms, SleepSlice);
                Thread.Sleep(step);
                ms -= step;
            }
        }
    }
}
#endif
