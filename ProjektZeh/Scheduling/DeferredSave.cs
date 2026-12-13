using System;
using ProjektZeh.Shared;

namespace ProjektZeh.Scheduling;

/// <summary>
/// Speichert im Hintergrund, der neueste Auftrag ersetzt einen noch wartenden (#1156). Ein <c>Flush</c> der Platte dauert im Gast
/// 250 bis 1200 ms, und der AHCI-Treiber wartet dabei aktiv: im Oberflaechenthread (Klasse Interactive) stehen so lange das Bild und
/// bei zwei CPUs auch laufende Programme. <paramref name="post"/> reiht auf einem Worker ein (<see cref="DedicatedWorker.Post"/>).
/// <para>
/// Sperren: <c>writing</c> umschliesst das Schreiben und kommt vor <c>StorageLock</c>; <see cref="Flush"/> deshalb nie unter der
/// Speicher-Sperre aufrufen. <c>gate</c> ist eine Blattsperre.
/// </para>
/// </summary>
internal sealed class DeferredSave(Func<Action, ResultErr> post)
{
    private readonly object writing = new(), gate = new();
    private Action? pending;

    /// <summary>Kehrt sofort zurueck. Nimmt der Worker nichts an, speichert der Aufrufer selbst.</summary>
    public void Run(Action save)
    {
        ArgumentNullException.ThrowIfNull(save);
        lock (gate)
        {
            bool queued = pending != null;
            pending = save;
            if (queued) return;
        }
        if (!post(Flush).IsOK()) Flush();
    }

    /// <summary>Schreibt einen wartenden Auftrag und wartet auf einen laufenden; danach steht alles bisher Beauftragte auf der Platte.</summary>
    public void Flush()
    {
        lock (writing)
        {
            Action? save;
            lock (gate)
            {
                save = pending;
                pending = null;
            }
            save?.Invoke();
        }
    }
}
