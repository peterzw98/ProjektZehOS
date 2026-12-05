using System;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ProjektZeh.Processes.Syscalls;

namespace ProjektZeh.Tests.Processes;

/// <summary>
/// Review #862 Befund 20: Socket- und Pipe-Puffer eines Laufs zählen gegen eine gemeinsame Grenze (<see cref="LinuxBufferBudget"/>).
/// Ohne sie band ein Prozess mit vollen socketpair-Richtungen Hunderte MiB Kernel-Heap.
/// </summary>
[TestClass]
public sealed class LinuxBufferBudgetTests
{
    private const int Stream = 1, Seqpacket = 5;
    private const long EAGAIN = 11;
    private const int Overhead = LinuxUnixSocket.MessageOverhead;

    private static long Send(LinuxUnixSocket s, int bytes, bool nonBlocking = true) =>
        s.Send(new byte[bytes], null, nonBlocking, null, out _);

    private static long Receive(LinuxUnixSocket s, int bytes) =>
        s.Receive(new byte[bytes], false, false, true, null, out _, out _);

    [TestMethod]
    public void ZweiVolleStreamPaareSperrenDasDritteBisGelesenWird()
    {
        // Platz für genau zwei Nachrichten zu 1500 Byte samt Aufschlag; die Kanäle selbst (208 KiB) wären längst nicht voll.
        var budget = new LinuxBufferBudget(2 * (1500 + Overhead) + 100);
        var (a1, b1) = LinuxUnixSocket.CreatePair(Stream, false, 1, budget);
        var (a2, _) = LinuxUnixSocket.CreatePair(Stream, false, 1, budget);
        var (a3, b3) = LinuxUnixSocket.CreatePair(Stream, false, 1, budget);

        Assert.AreEqual(1500, Send(a1, 1500));
        Assert.AreEqual(1500, Send(a2, 1500));
        Assert.AreEqual(2L * (1500 + Overhead), budget.Used);
        Assert.AreEqual(-EAGAIN, Send(a3, 100), "Grenze des Laufs erreicht: nicht blockierend -EAGAIN");
        Assert.AreEqual(0, a3.PollEvents(LinuxPipe.PollOut), "kein POLLOUT, solange die Grenze nichts zulässt");

        Assert.AreEqual(1500, Receive(b1, 4096));
        Assert.AreEqual(1500L + Overhead, budget.Used, "Lesen gibt Nutzbytes und Aufschlag zurück");
        Assert.AreNotEqual(0, a3.PollEvents(LinuxPipe.PollOut));
        Assert.AreEqual(100, Send(a3, 100));
        Assert.AreEqual(100, Receive(b3, 4096));
        Assert.AreEqual(1500L + Overhead, budget.Used);
    }

    [TestMethod]
    public void StreamSendetBisZurGrenzeUndSeqpacketNurGanz()
    {
        var budget = new LinuxBufferBudget(3000);
        var (s, _) = LinuxUnixSocket.CreatePair(Stream, false, 1, budget);
        Assert.AreEqual(3000 - Overhead, Send(s, 10000), "Stream: so viel, wie die Grenze zulässt");
        Assert.AreEqual(3000, budget.Used);

        var budget2 = new LinuxBufferBudget(2000);
        var (p, q) = LinuxUnixSocket.CreatePair(Seqpacket, false, 1, budget2);
        Assert.AreEqual(1000, Send(p, 1000));
        Assert.AreEqual(-EAGAIN, Send(p, 1000), "Seqpacket: ganz oder gar nicht");
        Assert.AreEqual(1000, Receive(q, 4096));
        Assert.AreEqual(0, budget2.Used);
    }

    [TestMethod]
    public void BlockierenderSchreiberWartetBisEinAnderesPaarGelesenWird()
    {
        var budget = new LinuxBufferBudget(1000 + Overhead);
        var (a1, b1) = LinuxUnixSocket.CreatePair(Seqpacket, false, 1, budget);
        var (a2, b2) = LinuxUnixSocket.CreatePair(Seqpacket, false, 1, budget);
        Assert.AreEqual(1000, Send(a1, 1000));

        Task<long> writer = Task.Run(() => Send(a2, 1000, nonBlocking: false));
        Assert.IsFalse(writer.Wait(200), "wartet an der Grenze des Laufs");
        Assert.AreEqual(1000, Receive(b1, 4096));
        Assert.IsTrue(writer.Wait(5000), "das Lesen eines anderen Paars gibt Platz frei (Scheiben von SliceMs)");
        Assert.AreEqual(1000, writer.Result);
        Assert.AreEqual(1000, Receive(b2, 4096));
        Assert.AreEqual(0, budget.Used);
    }

    [TestMethod]
    public void CloseMitUngelesenemGibtDieBuchungZurueck()
    {
        var budget = new LinuxBufferBudget();
        var (a, b) = LinuxUnixSocket.CreatePair(Stream, false, 1, budget);
        Assert.AreEqual(5000, Send(a, 5000));
        Assert.AreEqual(700, Send(b, 700));
        b.Close();
        Assert.AreEqual(700L + Overhead, budget.Used, "nur die Richtung zum geschlossenen Ende ist verworfen");
        a.Close();
        Assert.AreEqual(0, budget.Used);
    }

    [TestMethod]
    public void TeilweiseGeleseneStreamNachrichtenBleibenGebuchtBisIhrArrayFreiIst()
    {
        // Review #862 Befund 26: Teillesen gab Nutzbytes sofort zurück, das Array der Nachricht blieb aber bis zum letzten Byte erreichbar.
        // Drei Paare mit je 60000 gesendeten und 59999 gelesenen Bytes hielten 180000 Byte bei einer Grenze von 65536 (gebucht: 1539).
        const int Max = 65536, Size = 60000;
        var budget = new LinuxBufferBudget(Max);
        long retained = 0;
        int messages = 0;
        var pairs = new (LinuxUnixSocket A, LinuxUnixSocket B)[3];
        for (int i = 0; i < pairs.Length; i++)
        {
            pairs[i] = LinuxUnixSocket.CreatePair(Stream, false, 1, budget);
            long sent = Send(pairs[i].A, Size);
            if (sent > 0)
            {
                retained += sent; // ein Send ohne Wartepause legt genau eine Nachricht dieser Größe an
                messages++;
                Assert.AreEqual(sent - 1, Receive(pairs[i].B, (int)sent - 1));
            }

            Assert.IsTrue(retained + messages * (long)Overhead <= Max, $"Paar {i}: {retained} Byte gehalten bei einer Grenze von {Max}");
            Assert.IsTrue(budget.Used >= retained, $"Paar {i}: gehalten {retained}, gebucht nur {budget.Used}");
        }

        Assert.AreEqual(Size + Overhead + (Max - Size - 2 * Overhead) + Overhead, budget.Used, "erstes Paar ganz, zweites bis zur Grenze, drittes nichts");
        Assert.AreEqual(1, Receive(pairs[0].B, 4096), "das letzte Byte gibt das ganze Array frei");
        Assert.AreEqual(Max - Size - Overhead, budget.Used);
        pairs[1].B.Close();
        Assert.AreEqual(0, budget.Used, "Schließen gibt die teilgelesene Nachricht ganz zurück");
        foreach (var (a, b) in pairs)
        {
            a.Close();
            b.Close();
        }

        Assert.AreEqual(0, budget.Used);
    }

    [TestMethod]
    public void PipeWaechstNurInnerhalbDerGrenze()
    {
        // 3000 Byte lassen den Ring von 256 auf 4096 wachsen: 3840 gebucht.
        var budget = new LinuxBufferBudget(4096);
        var (r1, w1) = LinuxPipe.Create(null, true, budget);
        var (r2, w2) = LinuxPipe.Create(null, true, budget);
        Assert.AreEqual(3000, w1.Write(new byte[3000]));
        Assert.AreEqual(4096 - 256, budget.Used);

        Assert.AreEqual(-EAGAIN, w2.Write(new byte[3000]), "atomar und der zweite Ring darf nicht wachsen");
        Assert.AreEqual(0, w2.PollEvents(LinuxPipe.PollOut));
        Assert.AreEqual(200, w2.Write(new byte[200]), "was in den Anfangsring passt, geht");

        Assert.AreEqual(3000, r1.ReadInput(new byte[4096]));
        Assert.AreEqual(0, budget.Used, "der geleerte Ring fällt auf die Anfangsgröße zurück und gibt die Buchung frei");
        r1.Close();
        Assert.AreEqual(0, budget.Used);
        Assert.AreEqual(0, w2.PollEvents(LinuxPipe.PollOut), "poll verlangt Platz für PIPE_BUF: 200 + 4096 brauchte einen 8192er Ring");
        Assert.AreEqual(3000, w2.Write(new byte[3000]));
        Assert.AreEqual(3200, r2.ReadInput(new byte[8192]));
        w1.Close();
        w2.Close();
        r2.Close();
        Assert.AreEqual(0, budget.Used);
    }

    [TestMethod]
    public void GeleerteGewachsenePipesHaltenDieGrenzeNichtBesetzt()
    {
        // Review-P2: Viele einmal gewachsene, dann geleerte Pipes (z. B. über fork offen) dürfen die Grenze nicht füllen, sonst
        // bliebe jedes weitere Senden des Laufs stehen, obwohl nichts gepuffert ist.
        var budget = new LinuxBufferBudget(4096);
        var pipes = new (LinuxPipeReader R, LinuxPipeWriter W)[8];
        for (int i = 0; i < pipes.Length; i++)
        {
            pipes[i] = LinuxPipe.Create(null, true, budget);
            Assert.AreEqual(3000, pipes[i].W.Write(new byte[3000]), $"Pipe {i}");
            Assert.AreEqual(3000, pipes[i].R.ReadInput(new byte[4096]));
            Assert.AreEqual(0, budget.Used, $"Pipe {i} geleert");
        }

        var (a, b) = LinuxUnixSocket.CreatePair(Stream, false, 1, budget);
        Assert.AreEqual(1000, Send(a, 1000), "Senden geht weiter");
        Assert.AreEqual(1000, Receive(b, 4096));
        foreach (var (r, w) in pipes)
        {
            Assert.AreNotEqual(0, w.PollEvents(LinuxPipe.PollOut));
            w.Close();
            r.Close();
        }

        Assert.AreEqual(0, budget.Used);
    }

    [TestMethod]
    public void SeqpacketMeldetPollOutNurWennJedeAnnehmbareNachrichtInDieGrenzePasst()
    {
        // Review-P3: poll meldete bei Seqpacket bereit, sobald eine Nachricht mit einem Byte passte; send einer größeren gab -EAGAIN
        // und ein epoll-Schreiber kreiste. Stream sendet Teile und bleibt bereit.
        var budget = new LinuxBufferBudget(LinuxUnixSocket.Capacity + 1000);
        var (p, q) = LinuxUnixSocket.CreatePair(Seqpacket, false, 1, budget);
        var (s, t) = LinuxUnixSocket.CreatePair(Stream, false, 1, budget);
        Assert.AreEqual(1000, Send(p, 1000));
        Assert.AreNotEqual(0, p.PollEvents(LinuxPipe.PollOut), "alles, was der Kanal noch annimmt, passt in die Grenze");

        Assert.AreEqual(2000, Send(s, 2000));
        Assert.AreEqual(0, p.PollEvents(LinuxPipe.PollOut), "eine Nachricht bis zur Kanalgrenze passte nicht mehr");
        Assert.AreEqual(-EAGAIN, Send(p, LinuxUnixSocket.Capacity - 1000 - 2 * Overhead), "dieselbe Nachricht gibt -EAGAIN");
        Assert.AreNotEqual(0, s.PollEvents(LinuxPipe.PollOut), "Stream bleibt bereit");

        Assert.AreEqual(2000, Receive(t, 4096));
        Assert.AreNotEqual(0, p.PollEvents(LinuxPipe.PollOut));
        Assert.AreEqual(1000, Receive(q, 4096));
        Assert.AreEqual(0, budget.Used);
    }

    [TestMethod]
    public void AtomarerSchreiberBuchtNichtsWennErNichtSchreibt()
    {
        // Review-P3: ein atomarer Schreiber, der nicht ganz passt, bucht nichts vorab.
        var budget = new LinuxBufferBudget();
        var (r, w) = LinuxPipe.Create(null, true, budget);
        Assert.AreEqual(LinuxPipe.Capacity - 100, w.Write(new byte[LinuxPipe.Capacity - 100]));
        long used = budget.Used;
        Assert.AreEqual(LinuxPipe.Capacity - 256, used);
        Assert.AreEqual(-EAGAIN, w.Write(new byte[200]));
        Assert.AreEqual(used, budget.Used);
        Assert.AreEqual(LinuxPipe.Capacity - 100, r.ReadInput(new byte[LinuxPipe.Capacity]));
        Assert.AreEqual(0, budget.Used);
        w.Close();
        r.Close();
    }
}
