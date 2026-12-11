using System.Collections.Generic;
using System.Threading;

namespace ProjektZeh.Processes.Syscalls;

/// <summary>
/// Ein Deskriptor, der einen Wartenden von außen weckt (#1173). poll und epoll_wait über mehrere Deskriptoren melden sich bei allen an;
/// ohne das schliefen sie auf dem ersten und sahen Ereignisse der übrigen erst nach Ablauf ihrer Scheibe, im Gast bis zu zwei Ticks später.
/// </summary>
internal interface ILinuxPollNotify : ILinuxDescriptor
{
    /// <summary>
    /// Meldet <paramref name="waiter"/> an: Jede Änderung, die <see cref="ILinuxPollable.PollEvents"/> betreffen kann, ruft danach
    /// <see cref="LinuxPollWaiter.Signal"/>. false, wenn der Deskriptor gerade nicht wecken kann (unverbundenes oder lauschendes Socket, TCP nach außen).
    /// </summary>
    bool AddPollWaiter(LinuxPollWaiter waiter);

    /// <summary>Nimmt eine Anmeldung zurück; ohne Anmeldung folgenlos.</summary>
    void RemovePollWaiter(LinuxPollWaiter waiter);
}

/// <summary>
/// Ein Aufruf von poll oder epoll_wait, der auf mehrere Deskriptoren wartet. Das Signal bleibt gemerkt, bis <see cref="Wait"/> es abholt:
/// Wer sich erst anmeldet, dann die Bereitschaft prüft und dann wartet, verpasst kein Ereignis dazwischen.
/// <para>Sperre: das Objekt selbst, die innerste Sperre; <see cref="Signal"/> läuft unter der Sperre des Deskriptors, umgekehrt nie.</para>
/// </summary>
internal sealed class LinuxPollWaiter
{
    private readonly List<ILinuxPollNotify> _sources = new();
    private readonly object _gate = new();
    private bool _signaled;

    /// <summary>Meldet sich bei <paramref name="source"/> an, wenn der Deskriptor wecken kann; liefert, ob er es tut.</summary>
    public bool Attach(object? source)
    {
        if (source is not ILinuxPollNotify notify || !notify.AddPollWaiter(this))
        {
            return false;
        }

        _sources.Add(notify);
        return true;
    }

    /// <summary>
    /// Ob sich hier statt auf <paramref name="waitFor"/> warten lässt: Er weckt selbst, oder es gibt ihn nicht (epoll mit nur schon gemeldeten
    /// EPOLLET-Einträgen) und wenigstens ein anderer weckt.
    /// </summary>
    public bool Covers(object? waitFor) => waitFor is null ? _sources.Count > 0 : waitFor is ILinuxPollNotify notify && _sources.Contains(notify);

    /// <summary>Nimmt alle Anmeldungen zurück (am Ende des Aufrufs, auch bei einer Ausnahme).</summary>
    public void DetachAll()
    {
        foreach (ILinuxPollNotify source in _sources)
        {
            source.RemovePollWaiter(this);
        }

        _sources.Clear();
    }

    public void Signal()
    {
        lock (_gate)
        {
            if (!_signaled)
            {
                _signaled = true;
                Monitor.Pulse(_gate);
            }
        }
    }

    /// <summary>Wartet höchstens <paramref name="milliseconds"/> auf ein Signal und verbraucht es.</summary>
    public void Wait(long milliseconds)
    {
        lock (_gate)
        {
            if (!_signaled && milliseconds > 0)
            {
                Monitor.Wait(_gate, (int)milliseconds);
            }

            _signaled = false;
        }
    }
}

/// <summary>Angemeldete Wartende eines Deskriptors (oder eines Endes davon); jeder Zugriff unter dessen Sperre.</summary>
internal sealed class LinuxPollWaiterList
{
    private readonly List<LinuxPollWaiter> _waiters = new(0);

    /// <summary>Anzahl der Anmeldungen (Tests).</summary>
    public int Count => _waiters.Count;

    public void Add(LinuxPollWaiter waiter) => _waiters.Add(waiter);

    public void Remove(LinuxPollWaiter waiter) => _waiters.Remove(waiter);

    public void SignalAll()
    {
        for (int i = 0; i < _waiters.Count; i++)
        {
            _waiters[i].Signal();
        }
    }
}
