using System;

namespace ProjektZeh.Network;

/// <summary>
/// Bytepuffer einer App-Verbindung mit Blockkopien statt einzelner Bytes (#1156). Nicht threadsicher: Der Aufrufer haelt die Sperre der
/// Verbindung. Der Speicher waechst verdoppelnd bis <paramref name="limit"/>; die meisten Verbindungen tragen wenige KiB, und je Lauf
/// sind viele zugleich offen, deshalb wird die Grenze nicht sofort belegt.
/// </summary>
internal sealed class ByteRing(int limit)
{
    private const int FirstBytes = 4096;

    private byte[] data = [];
    private int head;

    public int Count { get; private set; }

    /// <summary>Freier Platz bis zur Grenze, unabhaengig vom schon belegten Speicher.</summary>
    public int Free => limit - Count;

    /// <summary>Haengt so viel an, wie unter die Grenze passt, und liefert die Zahl der Bytes.</summary>
    public int Write(ReadOnlySpan<byte> source)
    {
        int count = Math.Min(source.Length, Free);
        if (count == 0) return 0;
        if (Count + count > data.Length) Grow(Count + count);
        int tail = head + Count;
        if (tail >= data.Length) tail -= data.Length;
        int first = Math.Min(count, data.Length - tail);
        source[..first].CopyTo(data.AsSpan(tail));
        source[first..count].CopyTo(data);
        Count += count;
        return count;
    }

    /// <summary>Kopiert vom Anfang, ohne zu verbrauchen.</summary>
    public int Peek(Span<byte> destination)
    {
        int count = Math.Min(destination.Length, Count);
        int first = Math.Min(count, data.Length - head);
        data.AsSpan(head, first).CopyTo(destination);
        data.AsSpan(0, count - first).CopyTo(destination[first..]);
        return count;
    }

    public void Skip(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Count);
        Count -= count;
        head += count;
        if (head >= data.Length) head -= data.Length;
        if (Count == 0) head = 0;
    }

    public int Read(Span<byte> destination)
    {
        int count = Peek(destination);
        Skip(count);
        return count;
    }

    private void Grow(int needed)
    {
        int size = Math.Max(data.Length, Math.Min(FirstBytes, limit));
        while (size < needed) size = size > limit / 2 ? limit : size * 2;
        var next = new byte[size];
        Peek(next);
        data = next;
        head = 0;
    }
}
