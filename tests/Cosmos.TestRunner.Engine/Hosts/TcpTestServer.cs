using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Cosmos.TestRunner.Engine.Hosts;

/// <summary>
/// TCP test server for network testing with QEMU guests.
/// Handles four test scenarios:
/// 1. ClientConnectTest: Listens for kernel's TCP connection, receives data and echoes it back
/// 2. ServerConnectTest: Connects to the kernel's TCP server when the kernel asks for it
///    (<see cref="ConnectRequest"/>), sends data, expects echo
/// 3. CloseNoPeerFinTest: Listens for kernel's TCP connection, echoes, then deliberately
///    keeps its side of the connection open — the kernel's Close() must still succeed (issue #369)
/// 4. PeerClosesFirstTest (ZehOS patch tcp-passives-fin, see PATCHES.md): on <see cref="CloseFirstMessage"/>
///    closes its sending side and reads on until the kernel's FIN; a later connection asks for
///    the outcome with <see cref="CloseFirstResultMessage"/>
/// 5. StreamTest (ZehOS patch tcp-finwait-daten, see PATCHES.md): on <see cref="StreamMessage"/>
///    sends far more than the kernel reads, until the kernel's close ends the connection; a later
///    connection asks how the send ended with <see cref="StreamResultMessage"/>
/// </summary>
public class TcpTestServer : IDisposable
{
    /// <summary>
    /// The host request a kernel test sends once its listener is up: the
    /// server then connects to the kernel's TCP server and runs the echo
    /// exchange. Port 5558 is a QEMU <c>hostfwd</c>, so a connect from this
    /// side is accepted by slirp whether or not the guest listens yet, and
    /// what reaches the guest is slirp's SYN on its own retransmit schedule
    /// (6 s, then 12 s apart); a connect on a clock therefore misses a
    /// listener that comes up late, as it does on an arm64 runner without
    /// KVM (CosmosOS/Cosmos#3361). The request makes the SYN leave while
    /// the listener is up, by construction.
    /// </summary>
    public const string ConnectRequest = "tcp-connect";

    /// <summary>What a kernel sends to have this side close first.</summary>
    public const string CloseFirstMessage = "COSMOS_CLOSE_FIRST";

    /// <summary>
    /// What a kernel sends to learn how the last close-first connection ended:
    /// the number of bytes that came before its FIN, or "no FIN".
    /// </summary>
    public const string CloseFirstResultMessage = "COSMOS_CLOSE_RESULT";

    /// <summary>What a kernel sends to get a download it closes before the end.</summary>
    public const string StreamMessage = "COSMOS_STREAM";

    /// <summary>
    /// What a kernel sends to learn how the last download ended: "reset" or
    /// "closed" with the bytes written, "complete", or "open" when the
    /// download still ran <see cref="StreamResultWait"/> after the request.
    /// </summary>
    public const string StreamResultMessage = "COSMOS_STREAM_RESULT";

    // How much a download offers: far more than the kernel's receive buffer
    // (256 KiB) and slirp's socket buffers, so it only ends through the close.
    private const int StreamTotalBytes = 64 * 1024 * 1024;

    // Before the fix the kernel ignored the data behind its FIN and the send
    // hung for minutes; after it the RST ends it within a round trip, or at
    // slirp's next zero-window probe (a few seconds) when the buffer is full.
    private static readonly TimeSpan StreamResultWait = TimeSpan.FromSeconds(20);

    private readonly int _listenPort;
    private readonly int _connectPort;
    private readonly int _lingerPort;
    private TcpListener? _listener;
    private TcpListener? _lingerListener;
    private CancellationTokenSource? _cts;
    private Task? _listenerTask;
    private Task? _connectTask;
    private Task? _lingerTask;
    private bool _disposed;
    private TaskCompletionSource<string> _closeFirstResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task<string>? _streamResult;

    /// <summary>
    /// Number of connections accepted.
    /// </summary>
    public int ConnectionsAccepted { get; private set; }

    /// <summary>
    /// Number of echo responses sent.
    /// </summary>
    public int EchosSent { get; private set; }

    /// <summary>
    /// Last data received from kernel.
    /// </summary>
    public string? LastReceivedFromKernel { get; private set; }

    /// <summary>
    /// What the kernel's TCP server echoed back on the last <see cref="ConnectRequest"/>, null until it did.
    /// </summary>
    public string? LastEchoFromKernel { get; private set; }

    /// <summary>
    /// Creates a new TCP test server.
    /// </summary>
    /// <param name="listenPort">Port to listen for kernel connections (default 5557)</param>
    /// <param name="connectPort">Port to connect to kernel's server (default 5558)</param>
    /// <param name="lingerPort">Port to listen for kernel connections that are echoed but never closed from this side (default 5559)</param>
    public TcpTestServer(int listenPort = 5557, int connectPort = 5558, int lingerPort = 5559)
    {
        _listenPort = listenPort;
        _connectPort = connectPort;
        _lingerPort = lingerPort;
    }

    /// <summary>
    /// Starts the TCP test server tasks.
    /// </summary>
    public void Start()
    {
        if (_cts != null)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        ConnectionsAccepted = 0;
        EchosSent = 0;
        LastReceivedFromKernel = null;
        LastEchoFromKernel = null;

        // Task 1: Listen for kernel's TCP connections (kernel connects to us)
        try
        {
            _listener = new TcpListener(IPAddress.Any, _listenPort);
            _listener.Start();
            _listenerTask = AcceptConnectionsAsync(_cts.Token);
            Console.WriteLine($"[TcpTestServer] Listening for kernel connections on port {_listenPort}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Failed to start listener: {ex.Message}");
        }

        // Task 2, the connect to the kernel's TCP server, starts on the
        // kernel's request (TryDispatch), not here: see ConnectRequest.
        Console.WriteLine($"[TcpTestServer] Will connect to kernel on port {_connectPort} when it asks ({ConnectRequest})");

        // Task 3: Listen for kernel connections that we echo but never close
        // ourselves — validates the kernel's Close() against a lingering peer.
        try
        {
            _lingerListener = new TcpListener(IPAddress.Any, _lingerPort);
            _lingerListener.Start();
            _lingerTask = AcceptLingerConnectionsAsync(_cts.Token);
            Console.WriteLine($"[TcpTestServer] Listening for lingering-close connections on port {_lingerPort}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Failed to start linger listener: {ex.Message}");
        }
    }

    /// <summary>
    /// Stops the TCP server.
    /// </summary>
    public async Task StopAsync()
    {
        if (_cts == null)
        {
            return;
        }

        _cts.Cancel();

        _listener?.Stop();
        _lingerListener?.Stop();

        try
        {
            if (_listenerTask != null)
            {
                await _listenerTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }

        try
        {
            if (_connectTask != null)
            {
                await _connectTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }

        try
        {
            if (_lingerTask != null)
            {
                await _lingerTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }

        _cts.Dispose();
        _cts = null;
        _listener = null;
        _lingerListener = null;

        Console.WriteLine($"[TcpTestServer] Stopped. Connections: {ConnectionsAccepted}, Echos: {EchosSent}");
        if (LastReceivedFromKernel != null)
        {
            Console.WriteLine($"[TcpTestServer] Last received from kernel: {LastReceivedFromKernel}");
        }
    }

    /// <summary>
    /// Carries out a host request addressed to this server: on
    /// <see cref="ConnectRequest"/>, starts the connect-and-echo exchange
    /// with the kernel's TCP server and returns at once, the exchange running
    /// on its own task so the caller's UART scan is not held. Returns false
    /// for any other request, which is not this server's to handle.
    /// </summary>
    public bool TryDispatch(string request)
    {
        if (request != ConnectRequest)
        {
            return false;
        }

        if (_cts is null)
        {
            Console.WriteLine($"[TcpTestServer] Ignored '{request}': the server is not running");
            return true;
        }

        Console.WriteLine($"[TcpTestServer] {request}: connecting to kernel on port {_connectPort}");
        _connectTask = ConnectToKernelAsync(_cts.Token);
        return true;
    }

    /// <summary>
    /// Accepts incoming TCP connections from kernel and echoes received data.
    /// Kernel sends "COSMOS_TCP_TEST", we echo it back.
    /// </summary>
    private async Task AcceptConnectionsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(cancellationToken);
                ConnectionsAccepted++;
                Console.WriteLine($"[TcpTestServer] Accepted connection from {client.Client.RemoteEndPoint}");

                // Handle client in background
                _ = HandleClientAsync(client, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TcpTestServer] Accept error: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Handles a client connection - receives data and echoes it back.
    /// </summary>
    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            {
                var stream = client.GetStream();
                var buffer = new byte[1024];

                // Read data from kernel
                int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                if (bytesRead > 0)
                {
                    string receivedData = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                    LastReceivedFromKernel = receivedData;
                    Console.WriteLine($"[TcpTestServer] Received from kernel: '{receivedData}'");

                    if (receivedData == CloseFirstMessage)
                    {
                        string result = await CloseFirstAsync(client.Client, stream, cancellationToken);
                        Console.WriteLine($"[TcpTestServer] Closed first, kernel answered with: {result}");
                        _closeFirstResult.TrySetResult(result);
                        return;
                    }

                    if (receivedData == CloseFirstResultMessage)
                    {
                        string result = await _closeFirstResult.Task.WaitAsync(cancellationToken);
                        _closeFirstResult = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(result), cancellationToken);
                        return;
                    }

                    if (receivedData == StreamMessage)
                    {
                        // Published before it ends, so a result request can wait for it.
                        Task<string> download = StreamAsync(stream, cancellationToken);
                        _streamResult = download;
                        await download;
                        return;
                    }

                    if (receivedData == StreamResultMessage)
                    {
                        string result = await StreamResultAsync(cancellationToken);
                        Console.WriteLine($"[TcpTestServer] Download ended with: {result}");
                        await stream.WriteAsync(Encoding.ASCII.GetBytes(result), cancellationToken);
                        return;
                    }

                    // Echo back
                    await stream.WriteAsync(buffer, 0, bytesRead, cancellationToken);
                    EchosSent++;
                    Console.WriteLine($"[TcpTestServer] Echoed '{receivedData}' back to kernel");
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Client handler error: {ex.Message}");
        }
    }

    /// <summary>
    /// Sends <see cref="StreamTotalBytes"/> until the kernel's close ends the
    /// connection.
    /// </summary>
    /// <returns>"reset" or "closed" with the bytes written and the time since
    /// the first write, or "complete" when everything went out.</returns>
    private static async Task<string> StreamAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] chunk = new byte[16 * 1024];
        long written = 0;
        Stopwatch clock = Stopwatch.StartNew();
        try
        {
            while (written < StreamTotalBytes)
            {
                await stream.WriteAsync(chunk, cancellationToken);
                written += chunk.Length;
            }

            return "complete";
        }
        catch (IOException ex) when (ex.InnerException is SocketException socketError)
        {
            string how = socketError.SocketErrorCode == SocketError.ConnectionReset ? "reset" : "closed";
            string result = string.Create(CultureInfo.InvariantCulture,
                $"{how} {written} bytes {clock.ElapsedMilliseconds} ms ({socketError.SocketErrorCode})");
            Console.WriteLine($"[TcpTestServer] Download: {result}");
            return result;
        }
    }

    /// <summary>
    /// Waits up to <see cref="StreamResultWait"/> for the last download to end.
    /// </summary>
    private async Task<string> StreamResultAsync(CancellationToken cancellationToken)
    {
        Task<string>? download = _streamResult;
        _streamResult = null;
        if (download is null)
        {
            return "no download";
        }

        try
        {
            return await download.WaitAsync(StreamResultWait, cancellationToken);
        }
        catch (TimeoutException)
        {
            return "open";
        }
    }

    /// <summary>
    /// Closes the sending side and reads until the kernel closes its own.
    /// </summary>
    /// <returns>How many bytes came before the kernel's FIN, or "no FIN" when none came within 3 s.</returns>
    private static async Task<string> CloseFirstAsync(Socket socket, NetworkStream stream, CancellationToken cancellationToken)
    {
        socket.Shutdown(SocketShutdown.Send);

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        byte[] buffer = new byte[1024];
        int total = 0;
        try
        {
            int read;
            while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
            {
                total += read;
            }

            return total.ToString(CultureInfo.InvariantCulture);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return "no FIN";
        }
    }

    /// <summary>
    /// Accepts kernel connections on the linger port. Each connection is
    /// echoed once and then deliberately held open — no FIN from this side —
    /// until the run is torn down. Reproduces a peer that lingers after the
    /// kernel calls Close() (issue #369).
    /// </summary>
    private async Task AcceptLingerConnectionsAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var client = await _lingerListener!.AcceptTcpClientAsync(cancellationToken);
                Console.WriteLine($"[TcpTestServer] Accepted lingering-close connection from {client.Client.RemoteEndPoint}");

                // Handle client in background
                _ = HandleLingerClientAsync(client, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.OperationAborted)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TcpTestServer] Linger accept error: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Echoes the kernel's data back, then keeps the connection open without
    /// closing until cancellation. The kernel's FIN is ACKed by the OS stack
    /// but this side never sends its own FIN while the test is running.
    /// </summary>
    private async Task HandleLingerClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        try
        {
            var stream = client.GetStream();
            var buffer = new byte[1024];

            int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
            if (bytesRead > 0)
            {
                string receivedData = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                Console.WriteLine($"[TcpTestServer] Linger peer received: '{receivedData}', echoing and holding the connection open");

                await stream.WriteAsync(buffer, 0, bytesRead, cancellationToken);
            }

            // Hold our half of the connection open until the run ends.
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Console.WriteLine($"[TcpTestServer] Linger client handler error: {ex.Message}");
        }
        finally
        {
            client.Dispose();
        }
    }

    /// <summary>
    /// Connects to kernel's TCP server and sends test data.
    /// Kernel listens, we connect and send "TEST_FROM_HOST", expect echo.
    /// Runs when the kernel asks (<see cref="ConnectRequest"/>), so its
    /// listener is up when the SYN leaves; the attempts below cover a
    /// connect the host side refuses, not a guest that is not ready.
    /// </summary>
    private async Task ConnectToKernelAsync(CancellationToken cancellationToken)
    {
        int attempts = 0;
        while (!cancellationToken.IsCancellationRequested && attempts < 10)
        {
            try
            {
                using var client = new TcpClient();
                Console.WriteLine($"[TcpTestServer] Attempting to connect to kernel at localhost:{_connectPort} (attempt {attempts + 1})");

                // Connect to kernel's listening socket via QEMU port forward
                await client.ConnectAsync(IPAddress.Loopback, _connectPort, cancellationToken);
                Console.WriteLine($"[TcpTestServer] Connected to kernel");

                var stream = client.GetStream();

                // Send test data
                byte[] testData = Encoding.ASCII.GetBytes("TEST_FROM_HOST");
                await stream.WriteAsync(testData, 0, testData.Length, cancellationToken);
                Console.WriteLine($"[TcpTestServer] Sent 'TEST_FROM_HOST' to kernel");

                // Wait for echo
                var buffer = new byte[1024];
                int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length, cancellationToken);
                if (bytesRead > 0)
                {
                    string echoData = Encoding.ASCII.GetString(buffer, 0, bytesRead);
                    LastEchoFromKernel = echoData;
                    Console.WriteLine($"[TcpTestServer] Received echo from kernel: '{echoData}'");
                }

                // Success - exit loop
                break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TcpTestServer] Connect attempt {attempts + 1} failed: {ex.Message}");
                attempts++;
                await Task.Delay(500, cancellationToken);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _cts?.Cancel();
        _listener?.Stop();
        _lingerListener?.Stop();
        _cts?.Dispose();
    }
}
