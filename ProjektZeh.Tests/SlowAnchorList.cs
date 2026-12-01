using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using Org.BouncyCastle.X509;

namespace ProjektZeh.Tests;

/// <summary>
/// Ankerliste, deren erster Zugriff nach dem Scharfschalten die angegebene Zeit dauert: stellt am Host eine Kettenpruefung
/// nach, die laenger braucht als die Netzfrist (TCG mit 1 CPU, Block #761), ohne Testhaken im Kernelcode.
/// </summary>
internal sealed class SlowAnchorList(IList<X509Certificate> inner, TimeSpan delay) : IList<X509Certificate>
{
    private int slept;

    /// <summary>Wie oft verzoegert wurde.</summary>
    internal int Delays => Volatile.Read(ref slept);

    /// <summary>Der naechste Zugriff verzoegert wieder.</summary>
    internal void Rearm() => Interlocked.Exchange(ref armed, 1);

    private int armed = 1;

    private void Delay()
    {
        if (Interlocked.Exchange(ref armed, 0) == 1)
        {
            Thread.Sleep(delay);
            Interlocked.Increment(ref slept);
        }
    }

    public X509Certificate this[int index]
    {
        get { Delay(); return inner[index]; }
        set => throw new NotSupportedException();
    }

    public int Count { get { Delay(); return inner.Count; } }
    public bool IsReadOnly => true;
    public void Add(X509Certificate item) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(X509Certificate item) => inner.Contains(item);
    public void CopyTo(X509Certificate[] array, int arrayIndex) => inner.CopyTo(array, arrayIndex);
    public IEnumerator<X509Certificate> GetEnumerator() { Delay(); return inner.GetEnumerator(); }
    public int IndexOf(X509Certificate item) => inner.IndexOf(item);
    public void Insert(int index, X509Certificate item) => throw new NotSupportedException();
    public bool Remove(X509Certificate item) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
