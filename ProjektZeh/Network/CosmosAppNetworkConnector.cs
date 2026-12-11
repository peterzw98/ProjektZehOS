using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Org.BouncyCastle.Tls;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;
using ProjektZeh.Update;

namespace ProjektZeh.Network;

/// <summary>Ein langlebiger Worker kapselt die in Cosmos teilweise blockierenden Netzwerkaufrufe.</summary>
/// <remarks>
/// Neutral fuer alle App-Laufzeiten (N5-0): TCP-Aufbau, DNS und TLS liegen hier, Handles und Grenzen der Sitzung bei der
/// Laufzeit. Alle Connectoren teilen einen Worker; offene Verbindungen zaehlen je <see cref="AppNetworkQuota"/>.
/// <paramref name="createTls"/> erzeugt den TLS-Client im App-Thread und meldet fehlende Voraussetzungen als
/// <see cref="AppNetworkUnavailableException"/>; ohne Fabrik ist TLS nicht verfuegbar. Sie erhaelt die Frist der
/// Verbindung, damit der Client ihr die Rechenzeit der Zertifikatspruefung gutschreibt (<see cref="NetworkDeadline"/>).
/// </remarks>
internal sealed class CosmosAppNetworkConnector(AppNetworkQuota quota, Func<string, NetworkDeadline, TlsClient>? createTls = null)
    : IAppNetworkConnector
{
    private static readonly object Gate = new();
    private static readonly List<Connection> Connections = [];
    private static Thread? worker;
#if ZEHOS_NETWORK_TEST
    internal static Action? BeforeConnect;
    internal static Action? AfterConnect;
    // #770: markiert Socketschritte, damit Hosttests pruefen, dass keiner in der angehobenen Klasse liegt.
    internal static Action? BeforeTransfer;
    internal static int OpenConnections { get { lock (Gate) return Connections.Count; } }
    // Hosttests pruefen die Fristen mit kurzer Dauer statt 10 s zu warten; der Kernel kennt nur den festen Wert.
    internal static int TimeoutMs = 10000;
#else
    private const int TimeoutMs = 10000;
#endif

    // Vorbedingungen fuer App-TLS im Gastthread: Uhr und Hardwarezufall kosten wenig, die Anker liefert der Aufrufer
    // (im Kernel einmal je Kernellauf geparst). Jeder Fehler hier ist ENOSYS, nie ein spaeterer Protokollfehler.
    internal static TlsClient CreateAppClient(string host, Action<byte[]> fillRandom, Func<IList<Org.BouncyCastle.X509.X509Certificate>> anchors,
        DateTime utcNow, NetworkDeadline deadline)
    {
        IList<Org.BouncyCastle.X509.X509Certificate> trusted;
        try
        {
            TlsTransport.CheckClock(utcNow);
            fillRandom(new byte[16]);
            trusted = anchors();
        }
        catch (Exception exception) { throw new AppNetworkUnavailableException(exception); }
        return TlsTransport.CreateClient(host, fillRandom, trusted, utcNow, true, deadline);
    }

    public IAppNetworkConnection Open(string host, int port, bool tls)
    {
        TlsClient? client = null;
        var deadline = new NetworkDeadline(TimeoutMs);
        if (tls)
        {
            if (createTls == null) throw new AppNetworkUnavailableException(new NotSupportedException("TLS fehlt."));
            client = createTls(host, deadline);
        }
        // Erst nach der Fabrik: Uhr, Zufall und Anker zaehlen nicht zur Frist des Verbindungsaufbaus.
        deadline.Start();
        var connection = new Connection(host, port, client, deadline, quota);
        Exception? failure = null;
        lock (Gate)
        {
            // net_close gibt das Handle der App sofort frei, der Worker beendet die Verbindung aber erst in einer spaeteren Runde
            // (und nur, wenn er die Netzsperre bekommt). Schliessende Verbindungen zaehlen deshalb nicht gegen die Grenze der Quota,
            // sonst scheitert ein net_open direkt nach net_close mit EMFILE (#834). Das gilt auch fuer Verbindungen, die wegen Fehler
            // oder Zeitueberschreitung schon als schliessend markiert sind. Die Grenze gilt je Quota ueber alle Sitzungen.
            // Die Gesamtgrenze 2 x MaximumConnections je Quota haelt einen Worker im Rueckstand in Schranken; dass Cosmos so viele
            // gleichzeitige TCP-Sockets verkraftet, ist ungeprueft. Bei Rueckstand ist EMFILE weiter moeglich.
            CountLocked(quota, out int total, out int open);
            if (total >= 2 * quota.MaximumConnections || open >= quota.MaximumConnections) failure = new AppNetworkCapacityException();
            else
            {
                Connections.Add(connection);
                var started = StartWorkerLocked();
                if (!started.IsOK())
                {
                    Connections.Remove(connection);
                    failure = new InvalidOperationException(started.Message);
                }
                Monitor.Pulse(Gate);
            }
        }
        if (failure != null) throw failure;
        return connection;
    }

    // Ohne Allokation: laeuft unter Gate bei jedem Open.
    private static void CountLocked(AppNetworkQuota quota, out int total, out int open)
    {
        total = 0;
        open = 0;
        foreach (Connection connection in Connections)
        {
            if (connection.Quota != quota) continue;
            total++;
            if (!connection.Closing) open++;
        }
    }

    /// <summary>
    /// Startet den gemeinsamen Netzworker beim Boot, damit die erste App-Verbindung keinen Thread unter Spiel-Last anlegt
    /// (Cosmos prueft den Threadstack nicht, siehe ThreadStarter). Der Worker wartet ohne Verbindung auf Gate.
    /// </summary>
    public static ResultErr StartWorker()
    {
        lock (Gate) return StartWorkerLocked();
    }

    private static ResultErr StartWorkerLocked()
    {
        if (worker != null) return ResultErr.CreateSuccess();
        // Klasse Normal; nur die Rechenschritte des Handshakes laufen als Interaktiv (Connection.BeginCompute, #770).
        var started = ThreadStarter.TryStart(Work, placement: ThreadPlacement.Workers);
        if (!started.IsOK()) return started.Status;
        worker = started.Value;
#if ZEHOS_NETWORK_TEST
        // Im Hosttest darf der dauerhaft wartende Worker das Prozessende nicht aufhalten.
        worker!.IsBackground = true;
#endif
        return ResultErr.CreateSuccess();
    }

    private static void Work()
    {
        while (true)
        {
            Connection[] snapshot;
            lock (Gate)
            {
                while (Connections.Count == 0) Monitor.Wait(Gate);
                snapshot = Connections.ToArray();
            }
            foreach (Connection connection in snapshot)
            {
                try { connection.Step(); }
                catch (Exception) { connection.Fail(); }
                if (connection.Finished) lock (Gate) Connections.Remove(connection);
            }
            Thread.Sleep(10);
        }
    }

    private sealed class DnsFailureException(Exception inner) : Exception("DNS-Aufloesung fehlgeschlagen.", inner);

    // Mit TLS laufen Handshake und Entschluesselung nur im Worker und ausserhalb beider Sperren; unter
    // CosmosNetworkService.Gate stehen ausschliesslich Socketaufrufe, damit die Shell nicht auf einen Handshake wartet.
    private sealed class Connection(string host, int port, TlsClient? tlsClient, NetworkDeadline clock, AppNetworkQuota quota)
        : IAppNetworkConnection
    {
        private readonly int limit = quota.MaximumBufferedBytes;
        private readonly object gate = new();
        private readonly ByteRing input = new(quota.MaximumBufferedBytes);
        private readonly ByteRing output = new(quota.MaximumBufferedBytes);
        private readonly byte[] scratch = new byte[4096];
        private readonly byte[] cipherOut = new byte[4096];
        private readonly byte[] cipherIn = new byte[4096];
        private int cipherOutCount;
        private int cipherInCount;
        private bool socketEof;
        private TlsClientProtocol? tls;
        private Socket? socket;
        private int error = AppNetworkError.Again;
        private bool closing;
        private bool finished;
        private bool eof;
        public AppNetworkQuota Quota => quota;
        public bool Finished { get { lock (gate) return finished; } }
        public bool Closing { get { lock (gate) return closing; } }

        public int Status()
        {
            lock (gate)
            {
                if (error == AppNetworkError.Again && clock.Expired)
                {
                    error = AppNetworkError.TimedOut;
                    closing = true;
                }
                return error;
            }
        }

        public int Send(ReadOnlySpan<byte> data, out int written)
        {
            lock (gate)
            {
                written = 0;
                if (error != AppNetworkError.Success) return error;
                written = output.Write(data);
                return written == 0 && data.Length != 0 ? AppNetworkError.Again : AppNetworkError.Success;
            }
        }

        public int Receive(Span<byte> data, out int read)
        {
            lock (gate)
            {
                read = input.Read(data);
                if (read > 0 || data.Length == 0 || eof) return AppNetworkError.Success;
                return error == AppNetworkError.Success ? AppNetworkError.Again : error;
            }
        }

        public void Close() { lock (gate) closing = true; }

        public void Fail() { lock (gate) { error = AppNetworkError.Io; closing = true; } }

        public void Step()
        {
            bool shouldClose;
            lock (gate) shouldClose = closing;
            if (shouldClose) { Finish(); return; }
            if (socket == null) { Connect(); return; }
            Exception? failure = null;
            if (tls != null)
            {
                try { Encrypt(tls); }
                catch (Exception exception) { failure = exception; }
            }
            if (failure == null)
            {
                if (!Monitor.TryEnter(CosmosNetworkService.Gate)) return;
                try
                {
#if ZEHOS_NETWORK_TEST
                    BeforeTransfer?.Invoke();
#endif
                    if (tls == null) Transfer();
                    else TransferCipher(tls);
                }
                catch (Exception exception) { failure = exception; }
                finally { Monitor.Exit(CosmosNetworkService.Gate); }
            }
            if (failure == null && tls != null)
            {
                // Waehrend des Handshakes rechnet Decrypt Schluesselaustausch und Zertifikatspruefung (OfferInput).
                bool computing = !tls.IsConnected;
                if (computing) BeginCompute();
                try { Decrypt(tls); }
                catch (Exception exception) { failure = exception; }
                finally { if (computing) EndCompute(); }
            }
            if (failure != null) { lock (gate) { error = MapError(failure); closing = true; } Finish(); }
        }

        // #770: Unter TCG mit einer CPU belegte die Hauptschleife (Interaktiv) bei laufendem NetSurf im gemessenen Lauf 78 von
        // 92 s; der Worker (Normal) bekam daneben nur Restzeit und Aushungerungsscheiben, 8 s Pruefung dauerten 92 s und
        // ueberschritten jede Frist. Deshalb laufen nur die reinen Rechenschritte des Handshakes (ClientHello, Decrypt bis zum
        // Handshake-Ende) als Interaktiv und teilen sich die CPU dann im Wechsel mit der Hauptschleife. Darin liegt kein
        // Socketaufruf und kein Warten auf das Netz: DNS, Connect, Send und Receive bleiben Normal. Der Klassenwechsel des
        // laufenden Threads wirkt ab dem naechsten Tick oder der naechsten Auswahl (ClassRunQueues.SetClass); eine laufende
        // Normal-Scheibe rechnet er dann als Interaktiv-Thread weiter, ohne erst neu eingereiht zu werden.
        private static void BeginCompute() => ThreadStarter.ApplyClass(ThreadClass.Interactive);

        private static void EndCompute() => ThreadStarter.ApplyClass(ThreadClass.Normal);

        private void Connect()
        {
            if (!Monitor.TryEnter(CosmosNetworkService.Gate)) return;
            bool cancelled;
            Exception? failure = null;
            Socket? next = null;
            try
            {
                lock (gate) cancelled = closing;
                if (!cancelled)
                {
                    try
                    {
                        CosmosNetworkService.EnsureAddress();
                        string address;
                        try { address = CosmosNetworkService.Resolve(host, CancellationToken.None).ToString()!; }
                        catch (Exception exception) { throw new DnsFailureException(exception); }
                        lock (gate)
                        {
                            if (clock.Expired) { error = AppNetworkError.TimedOut; closing = true; }
                            cancelled = closing;
                        }
                        if (!cancelled)
                        {
                            CosmosHttpUpdateSource.RandomizeTcpStart();
                            next = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
#if ZEHOS_NETWORK_TEST
                            BeforeConnect?.Invoke();
#endif
                            lock (gate) cancelled = closing;
                            if (!cancelled)
                            {
                                next.Connect(IPAddress.Parse(address), port);
#if ZEHOS_NETWORK_TEST
                                AfterConnect?.Invoke();
#endif
                            }
                            else { next.Close(0); next = null; }
                        }
                    }
                    catch (Exception exception) { failure = exception; }
                    if (failure != null && next != null)
                    {
                        try { next.Close(0); }
                        catch (Exception) { failure = new InvalidOperationException("TCP-Bereinigung fehlgeschlagen.", failure); }
                    }
                }
            }
            finally { Monitor.Exit(CosmosNetworkService.Gate); }
            if (failure != null)
            {
                lock (gate) error = MapError(failure);
                Finish();
                return;
            }
            if (cancelled) { Finish(); return; }
            socket = next;
            if (tlsClient != null)
            {
                // ClientHello entsteht hier ausserhalb der Sperren; der Status bleibt EAGAIN bis zum Handshake-Ende.
                BeginCompute();
                try
                {
                    tls = new TlsClientProtocol();
                    tls.Connect(tlsClient);
                }
                catch (Exception exception)
                {
                    tls = null;
                    lock (gate) { error = MapError(exception); closing = true; }
                }
                finally { EndCompute(); }
                if (tls == null)
                {
                    Finish();
                    return;
                }
            }
            lock (gate)
            {
                if (clock.Expired) { error = AppNetworkError.TimedOut; closing = true; }
                else if (tls == null) error = AppNetworkError.Success;
            }
        }

        // Klartext der App erst nach dem Handshake und nur, wenn kein Chiffretext mehr aussteht (Gegendruck).
        private void Encrypt(TlsClientProtocol protocol)
        {
            if (protocol.IsConnected && cipherOutCount == 0 && protocol.GetAvailableOutputBytes() == 0)
            {
                int count;
                lock (gate) count = output.Read(scratch);
                if (count > 0) protocol.WriteApplicationData(scratch, 0, count);
            }
            if (cipherOutCount < cipherOut.Length)
                cipherOutCount += protocol.ReadOutput(cipherOut, cipherOutCount, cipherOut.Length - cipherOutCount);
        }

        private void TransferCipher(TlsClientProtocol protocol)
        {
            Socket current = socket!;
            if (cipherOutCount > 0 && current.Poll(0, SelectMode.SelectWrite))
            {
                int sent = current.Send(cipherOut, 0, cipherOutCount, SocketFlags.None);
                if (sent <= 0) throw new SocketException();
                Buffer.BlockCopy(cipherOut, sent, cipherOut, 0, cipherOutCount - sent);
                cipherOutCount -= sent;
            }
            int waiting;
            lock (gate) waiting = input.Count;
            // Neue Records erst, wenn App-Puffer und noch nicht abgeholter Klartext zusammen unter der Grenze liegen.
            if (!socketEof && cipherInCount == 0 && waiting + protocol.GetAvailableInputBytes() < limit &&
                current.Poll(0, SelectMode.SelectRead))
            {
                cipherInCount = current.Receive(cipherIn, 0, cipherIn.Length, SocketFlags.None);
                if (cipherInCount == 0) socketEof = true;
            }
        }

        private void Decrypt(TlsClientProtocol protocol)
        {
            if (cipherInCount > 0)
            {
                protocol.OfferInput(cipherIn, 0, cipherInCount);
                cipherInCount = 0;
            }
            int count;
            lock (gate) count = Math.Min(scratch.Length, input.Free);
            count = Math.Min(count, protocol.GetAvailableInputBytes());
            if (count > 0)
            {
                protocol.ReadInput(scratch, 0, count);
                lock (gate) input.Write(scratch.AsSpan(0, count));
            }
            // Erst wenn aller Klartext abgeholt ist: Endet TCP ohne close_notify, im Handshake oder mitten in einem Record,
            // ist das ein Abbruch (ECONNRESET) und kein Protokollfehler.
            bool drained = protocol.GetAvailableInputBytes() == 0;
            if (socketEof && drained && !protocol.IsClosed) throw new TlsNoCloseNotifyException();
            lock (gate)
            {
                // Die Frist gilt auch ohne Status-Aufruf der App: ein zu spaeter Handshake ist kein Erfolg.
                if (error == AppNetworkError.Again && clock.Expired)
                {
                    error = AppNetworkError.TimedOut;
                    closing = true;
                }
                else if (error == AppNetworkError.Again && protocol.IsConnected) error = AppNetworkError.Success;
                if (protocol.IsClosed && drained) eof = true;
            }
        }

        private void Transfer()
        {
            Socket current = socket!;
            int count;
            lock (gate) count = output.Peek(scratch);
            // Ein Block je Runde: Ob Cosmos beim Senden das Fenster der Gegenstelle einhaelt, ist nicht geprueft.
            if (count > 0 && current.Poll(0, SelectMode.SelectWrite))
            {
                int sent = current.Send(scratch, 0, count, SocketFlags.None);
                if (sent <= 0) throw new SocketException();
                lock (gate) output.Skip(sent);
            }
            // Alles abholen, was schon da ist und in den App-Puffer passt: Mit einem Block je Runde lag die Grenze bei 4096 Byte je
            // 10 ms, also rund 400 KB/s je Verbindung, gemessen 200 KiB/s (#1156). Der App-Puffer begrenzt die Schleife, auch wenn die
            // App nebenher liest; sonst hielte eine schnelle Verbindung CosmosNetworkService.Gate beliebig lange.
            int budget = limit;
            while (budget > 0)
            {
                lock (gate) count = eof ? 0 : Math.Min(Math.Min(scratch.Length, budget), input.Free);
                if (count == 0 || !current.Poll(0, SelectMode.SelectRead)) return;
                int received = current.Receive(scratch, 0, count, SocketFlags.None);
                lock (gate)
                {
                    if (received == 0) eof = true;
                    else input.Write(scratch.AsSpan(0, received));
                }
                budget -= received;
            }
        }

        private void Finish()
        {
            if (tls != null)
            {
                // close_notify nach Moeglichkeit; ein Fehler dabei wird laut ABI nicht an die App gemeldet. Steht noch ein
                // Teilrecord aus, entfaellt es, sonst laege close_notify mitten in diesem Record.
                int length = 0;
                try
                {
                    if (cipherOutCount == 0 && tls.IsConnected && !tls.IsClosed)
                    {
                        tls.Close();
                        length = tls.ReadOutput(cipherOut, 0, cipherOut.Length);
                    }
                }
                catch (Exception) { length = 0; }
                cipherOutCount = length;
                tls = null;
            }
            if (socket != null)
            {
                if (!Monitor.TryEnter(CosmosNetworkService.Gate)) return;
                if (cipherOutCount > 0)
                {
                    // Nur ein sofort moeglicher Versuch, damit die Shell nicht auf einen vollen Sendepuffer wartet.
                    try { if (socket.Poll(0, SelectMode.SelectWrite)) socket.Send(cipherOut, 0, cipherOutCount, SocketFlags.None); }
                    catch (Exception) { }
                    cipherOutCount = 0;
                }
                try { socket.Close(0); } catch (Exception) { lock (gate) error = AppNetworkError.Io; }
                Monitor.Exit(CosmosNetworkService.Gate);
                socket = null;
            }
            lock (gate) finished = true;
        }

        // Cosmos 3.0.94 meldet einen gescheiterten Connect nur als allgemeine Exception und einen Abbruch durch RST wie ein
        // Verbindungsende; die eigenen Werte entstehen deshalb nur mit Socketfehlern des Hosts, im Kernel bleibt es bei EIO.
        // EPERM nur fuer die eigene Zertifikatspruefung, nicht anhand der Alertnummer; Alerts des Servers sind EPROTO.
        // BouncyCastle kann die Ablehnung in eine eigene Ausnahme einpacken, daher die ganze Kette pruefen.
        private static int MapError(Exception exception)
        {
            for (Exception? current = exception; current != null; current = current.InnerException)
                if (current is TlsCertificateRejectedException) return AppNetworkError.NotPermitted;
            return MapOuterError(exception);
        }

        private static int MapOuterError(Exception exception) => exception switch
        {
            DnsFailureException => AppNetworkError.NameNotFound,
            TlsNoCloseNotifyException => AppNetworkError.ConnectionReset,
            TlsException => AppNetworkError.Protocol,
            SocketException socketError => socketError.SocketErrorCode switch
            {
                SocketError.ConnectionRefused => AppNetworkError.ConnectionRefused,
                SocketError.ConnectionReset => AppNetworkError.ConnectionReset,
                SocketError.HostUnreachable => AppNetworkError.HostUnreachable,
                SocketError.TimedOut => AppNetworkError.TimedOut,
                _ => AppNetworkError.Io
            },
            _ => AppNetworkError.Io
        };
    }
}
