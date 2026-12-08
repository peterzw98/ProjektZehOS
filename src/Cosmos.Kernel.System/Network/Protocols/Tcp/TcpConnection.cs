// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

/*
* PROJECT:          Cosmos OS Development
* CONTENT:          TCP Connection
* PROGRAMMERS:      Valentin Charbonnier <valentinbreiz@gmail.com>
*                   Port of Cosmos Code.
*/

using System.Buffers;
using Cosmos.Kernel.Core.IO;
using Cosmos.Kernel.System.Timers;

namespace Cosmos.Kernel.System.Network.Protocols.Tcp;

/// <summary>
/// Used to manage the TCP state machine.
/// Handle received packets according to current TCP connection Status. Also contains TCB (Transmission Control Block) information.
/// </summary>
/// <remarks>
/// See <a href="https://datatracker.ietf.org/doc/html/rfc793">RFC 793</a> for more information.
/// </remarks>
internal class TcpConnection : IDisposable
{
    /// <summary>
    /// The TCP window size: how much the peer may send before it waits for an
    /// acknowledgment. 32 KiB (23 full segments) fits the 32 receive
    /// descriptors of an e1000 between two drains, where the controller's
    /// interrupt does not reach the kernel and a timer drains it; at 8 KiB a
    /// download ran at 8 KiB per round trip.
    /// </summary>
    public const ushort TcpWindowSize = 32768;

    /// <summary>
    /// ZehOS patch tcp-receive-window, see PATCHES.md: the most received bytes
    /// a connection holds unread. The advertised window is the free room below
    /// this limit, capped at <see cref="TcpWindowSize"/>, so a reader slower
    /// than the network stops the peer instead of letting the buffer grow
    /// without bound (a download held 23 MB unread and the next doubling of the
    /// array failed). Eight full windows, so a reader that takes its bytes in
    /// bursts does not slow a download it keeps up with.
    /// </summary>
    public const int ReceiveBufferLimit = 8 * TcpWindowSize;

    /// <summary>
    /// The first port of the dynamic range <see cref="GetDynamicPort"/> hands out.
    /// </summary>
    public const ushort DynamicPortStart = 49152;

    private static ushort s_nextPort = DynamicPortStart;

    // A plain counter, not the clock-driven initial sequence number generator RFC 793 describes.
    private static uint s_sequenceCounter = 1000;

    /// <summary>
    /// A list of currently active connections.
    /// </summary>
    private static List<TcpConnection> Connections { get; } = [];

    /// <summary>
    /// String / enum correspondence (used for debugging)
    /// </summary>
    public static readonly string[] Table =
    [
        "LISTEN",
        "SYN_SENT",
        "SYN_RECEIVED",
        "ESTABLISHED",
        "FIN_WAIT1",
        "FIN_WAIT2",
        "CLOSE_WAIT",
        "CLOSING",
        "LAST_ACK",
        "TIME_WAIT",
        "CLOSED"
    ];

    #region TCB

    /// <summary>
    /// The local end-point.
    /// </summary>
    public EndPoint LocalEndPoint { get; }

    /// <summary>
    /// The remote end-point.
    /// </summary>
    public EndPoint RemoteEndPoint { get; }

    /// <summary>
    /// The connection Transmission Control Block.
    /// </summary>
    public TransmissionControlBlock TCB { get; }

    #endregion

    /// <summary>
    /// The connection status.
    /// </summary>
    public Status Status { get; set; }

    /// <summary>
    /// ZehOS patch tcp-synsent-rst, see PATCHES.md: set when the peer
    /// answered our SYN with an acceptable RST, so connect can report
    /// ConnectionRefused instead of waiting for its timeout. Whoever sends a
    /// new SYN clears it.
    /// </summary>
    public bool Refused { get; set; }

    /// <summary>
    /// Whether the connection has been detached from its owning socket:
    /// Close() already returned but the peer has not finished the FIN
    /// handshake yet. A detached state machine keeps processing packets in
    /// the background and is removed from <see cref="Connections"/> as soon
    /// as it reaches <see cref="Status.CLOSED"/>.
    /// </summary>
    public bool Detached { get; set; }

    /// <summary>
    /// The received data buffer, a plain array the connection owns rather
    /// than one from <see cref="ArrayPool{T}.Shared"/>. The receive path grows
    /// it on the kit worker under the stack's lock (<see cref="NetworkStackLock"/>),
    /// and every other access takes the same lock.
    /// </summary>
    private byte[] _data = [];
    /// <summary>
    /// Holds real data length as _data is usually longer.
    /// </summary>
    private int _dataLength;

    private int _dataOffset;

    /// <summary>
    /// The received bytes not consumed yet, unsynchronized: the receive path
    /// appends to them on the kit worker and may move them to a bigger array
    /// at any moment. The hosted tests read it; kernel code uses
    /// <see cref="DataLength"/> and <see cref="ReadData"/>.
    /// </summary>
    public ReadOnlySpan<byte> Data => _data.AsSpan().Slice(_dataOffset, _dataLength);

    /// <summary>
    /// How many received bytes wait to be consumed. A single read of one
    /// field, so any thread may take it without the stack's lock: it never
    /// sees a half-updated buffer, only a count the receive path may raise
    /// right after.
    /// </summary>
    public int DataLength => Volatile.Read(ref _dataLength);

    private TcpConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        LocalEndPoint = new EndPoint(localIp, localPort);
        RemoteEndPoint = new EndPoint(remoteIp, remotePort);
        TCB = new TransmissionControlBlock();
    }

    #region Static

    /// <summary>
    /// Creates a TCP connection object.
    /// </summary>
    /// <returns>The new <see cref="TcpConnection"/>, registered in the connection table.</returns>
    internal static TcpConnection CreateNewConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        return CreateConnection(localPort, remotePort, localIp, remoteIp);
    }

    /// <summary>
    /// Creates a connection and adds it to the table, under the stack's lock:
    /// the kit worker looks connections up in the same table, and
    /// <see cref="List{T}.Add"/> counts the new slot before it stores into it.
    /// A caller that sets the connection up further before the worker may
    /// see it (its status, its end points) holds the lock around both.
    /// </summary>
    /// <returns>The new <see cref="TcpConnection"/>, registered in the connection table.</returns>
    public static TcpConnection CreateConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        TcpConnection tcp = new(localPort, remotePort, localIp, remoteIp);
        using (NetworkStackLock.Enter())
        {
            Connections.Add(tcp);
        }

        return tcp;
    }

    /// <summary>
    /// Gets a dynamic port (simple incrementing approach for AOT compatibility).
    /// </summary>
    /// <returns>A port no registered connection uses locally, or 0 when all <paramref name="tries"/> ports tried are in use.</returns>
    public static ushort GetDynamicPort(int tries = 10)
    {
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < tries; i++)
            {
                ushort port = s_nextPort++;
                if (s_nextPort >= 65535)
                {
                    s_nextPort = DynamicPortStart;
                }

                if (!IsLocalPortInUse(port))
                {
                    return port;
                }
            }

            return 0;
        }
    }

    /// <summary>
    /// Whether a connection in the table uses <paramref name="port"/> locally.
    /// Under the stack's lock: the kit worker removes closed connections from
    /// the table, which would skip an entry or break an enumerator mid-scan.
    /// </summary>
    private static bool IsLocalPortInUse(ushort port)
    {
        for (int i = 0; i < Connections.Count; i++)
        {
            if (Connections[i].LocalEndPoint.Port == port)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Gets a TCP connection object that matches the specified local and remote ports and addresses.
    /// Called by the receive path, under the stack's lock.
    /// </summary>
    internal static TcpConnection? GetConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.Equals(localPort, remotePort, localIp, remoteIp))
            {
                return connection;
            }
        }

        // A listener answers for any remote end, so it is only picked once no
        // established connection matched.
        for (int i = 0; i < Connections.Count; i++)
        {
            TcpConnection connection = Connections[i];
            if (connection.LocalEndPoint.Port == localPort && connection.Status == Status.LISTEN)
            {
                return connection;
            }
        }

        return null;
    }

    /// <summary>
    /// Removes a TCP connection object that matches the specified local and remote ports and addresses.
    /// </summary>
    /// <returns>True when a connection was removed, false when none matched.</returns>
    public static bool RemoveConnection(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        // Locked from the search to the removal, for the same reason as the
        // overload below.
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < Connections.Count; i++)
            {
                TcpConnection conn = Connections[i];
                if (conn.Equals(localPort, remotePort, localIp, remoteIp))
                {
                    conn.Dispose();
                    Connections.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Removes a TCP connection object by reference.
    /// </summary>
    /// <returns>True when the connection was removed, false when it was not registered.</returns>
    public static bool RemoveConnection(TcpConnection connection)
    {
        // Locked from the search to the removal: the kit worker reaps closed
        // connections from the same table, and an index found before it
        // removed an earlier entry would take out the next connection
        // instead.
        using (NetworkStackLock.Enter())
        {
            for (int i = 0; i < Connections.Count; i++)
            {
                TcpConnection conn = Connections[i];
                if (ReferenceEquals(conn, connection))
                {
                    conn.Dispose();
                    Connections.RemoveAt(i);
                    return true;
                }
            }

            return false;
        }
    }

    #endregion

    /// <summary>
    /// Handles incoming TCP packets according to the current connection status.
    /// </summary>
    internal void ReceiveData(TcpPacket packet)
    {
        ReceiveDataInternal(packet);

        // A detached connection has no owner left to clean it up — reap it
        // from the connection table once the state machine lands on CLOSED.
        if (Detached && Status == Status.CLOSED)
        {
            Serial.WriteString("[TCP] Detached connection closed, reaping\n");
            RemoveConnection(this);
        }
    }

    private void ReceiveDataInternal(TcpPacket packet)
    {
        if (Status == Status.LISTEN)
        {
            ProcessListen(packet);
        }
        else if (Status == Status.SYN_SENT)
        {
            ProcessSynSent(packet);
        }
        else if (Status == Status.CLOSED)
        {
            // Connection is closed - just ignore all packets
            // Don't send RST as the connection state may be invalid
            Serial.WriteString("[TCP] Packet received on CLOSED connection, ignoring\n");
            return;
        }
        else if (Status == Status.TIME_WAIT)
        {
            // In TIME_WAIT, just ignore packets (we've already sent final ACK)
            Serial.WriteString("[TCP] Packet received in TIME_WAIT, ignoring\n");
        }
        else if (Status is Status.FIN_WAIT1 or Status.FIN_WAIT2 && IsNewDataAfterClose(packet))
        {
            AbortOnDataAfterClose(packet);
        }
        else
        {
            // Check sequence number and segment data. ZehOS patch
            // tcp-receive-window, see PATCHES.md: a segment may end right at
            // the window's edge (<=, was <). With the window now shrinking to
            // the free buffer room, < turned away the segment that filled it
            // exactly and, at a zero window, every pure ACK and FIN at RcvNxt.
            if (TCB.RcvNxt <= packet.SequenceNumber && packet.SequenceNumber + packet.TcpDataLength <= TCB.RcvNxt + TCB.RcvWnd)
            {
                switch (Status)
                {
                    case Status.SYN_RECEIVED:
                        ProcessSynReceived(packet);
                        break;
                    case Status.ESTABLISHED:
                        ProcessEstablished(packet);
                        break;
                    case Status.FIN_WAIT1:
                        ProcessFinWait1(packet);
                        break;
                    case Status.FIN_WAIT2:
                        ProcessFinWait2(packet);
                        break;
                    case Status.CLOSE_WAIT:
                        ProcessCloseWait(packet);
                        break;
                    case Status.CLOSING:
                        ProcessClosing(packet);
                        break;
                    case Status.LAST_ACK:
                        ProcessCloseWait(packet);
                        break;
                    default:
                        Serial.WriteString($"[TCP] Unknown TCP connection state = {(int)Status}\n");
                        break;
                }
            }
            else
            {
                if (!packet._rst)
                {
                    SendEmptyPacket(TcpFlags.ACK);
                }

                Serial.WriteString("[TCP] Sequence number or segment data invalid, packet passed.\n");
            }
        }
    }

    #region Process Status

    /// <summary>
    /// Processes a TCP LISTEN state packet and updates the connection status accordingly.
    /// </summary>
    public void ProcessListen(TcpPacket packet)
    {
        if (packet._rst)
        {
            Serial.WriteString("[TCP] RST received at LISTEN state, packet passed.\n");
        }
        else if (packet._fin)
        {
            Serial.WriteString("[TCP] Connection closed! (FIN received on LISTEN state)\n");
        }
        else if (packet._ack)
        {
            TCB.RcvNxt = packet.SequenceNumber;
            TCB.SndNxt = packet.AckNumber;

            Status = Status.ESTABLISHED;
        }
        else if (packet._syn)
        {
            LocalEndPoint.Address = IPConfig.FindNetwork(packet.SourceIP) ?? throw new Exception("Address can not be null");
            RemoteEndPoint.Address = packet.SourceIP;
            RemoteEndPoint.Port = packet.SourcePort;

            uint sequenceNumber = s_sequenceCounter++;

            TCB.SndUna = sequenceNumber;
            TCB.SndNxt = sequenceNumber;
            TCB.SndWnd = TcpWindowSize;
            TCB.SndUp = 0;
            TCB.SndWl1 = packet.SequenceNumber - 1;
            TCB.SndWl2 = 0;
            TCB.ISS = sequenceNumber;

            TCB.RcvNxt = packet.SequenceNumber + 1;
            TCB.RcvWnd = TcpWindowSize;
            TCB.RcvUp = 0;
            TCB.IRS = packet.SequenceNumber;

            SendEmptyPacket(TcpFlags.SYN | TcpFlags.ACK);

            Status = Status.SYN_RECEIVED;
        }
    }

    /// <summary>
    /// Processes a TCP SYN_RECEIVED state packet and updates the connection status accordingly.
    /// </summary>
    public void ProcessSynReceived(TcpPacket packet)
    {
        if (packet._ack)
        {
            if (TCB.SndUna <= packet.AckNumber && packet.AckNumber <= TCB.SndNxt)
            {
                TCB.SndWnd = packet.WindowSize;
                TCB.SndWl1 = packet.SequenceNumber;
                TCB.SndWl2 = packet.SequenceNumber;

                Status = Status.ESTABLISHED;
            }
            else
            {
                SendEmptyPacket(TcpFlags.RST, packet.AckNumber);
            }
        }
    }

    /// <summary>
    /// Processes a SYN_SENT state TCP packet and updates the connection state accordingly.
    /// </summary>
    public void ProcessSynSent(TcpPacket packet)
    {
        // ZehOS patch tcp-synsent-rst, see PATCHES.md: RFC 9293 section
        // 3.10.7.3 checks the ACK, then RST, before SYN. A closed port answers
        // the SYN with RST|ACK; the ACK branch below used to take that for the
        // handshake's last step and reported ESTABLISHED. An RST counts only
        // with an acceptable ACK, otherwise it is dropped (blind reset).
        if (packet._rst)
        {
            if (packet._ack && IsSynSentAckAcceptable(packet.AckNumber))
            {
                // Before Status: a waiter that sees CLOSED reads the reason.
                Refused = true;
                Status = Status.CLOSED;
                Serial.WriteString("[TCP] Connection refused by remote computer.\n");
            }
            else
            {
                Serial.WriteString("[TCP] RST without acceptable ACK at SYN_SENT, dropped.\n");
            }
            return;
        }

        if (packet._syn)
        {
            TCB.IRS = packet.SequenceNumber;
            TCB.RcvNxt = packet.SequenceNumber + 1;

            if (packet._ack)
            {
                TCB.SndUna = packet.AckNumber;
                TCB.SndWnd = packet.WindowSize;
                TCB.SndWl1 = packet.SequenceNumber;
                TCB.SndWl2 = packet.AckNumber;

                SendEmptyPacket(TcpFlags.ACK);

                Status = Status.ESTABLISHED;
            }
            else if (packet.FlagBits == (byte)TcpFlags.SYN)
            {
                Status = Status.CLOSED;
                Serial.WriteString("[TCP] Simultaneous open not supported.\n");
            }
            else
            {
                Status = Status.CLOSED;
                Serial.WriteString($"[TCP] Connection closed! ({packet.GetFlags()} received on SYN_SENT state)\n");
            }
        }
        else if (packet._ack)
        {
            // Check for bad ACK packet
            if ((int)packet.AckNumber - TCB.ISS < 0 || packet.AckNumber - TCB.SndNxt > 0)
            {
                SendEmptyPacket(TcpFlags.RST, packet.AckNumber);
                Serial.WriteString("[TCP] Bad ACK received at SYN_SENT.\n");
            }
            else
            {
                TCB.RcvNxt = packet.SequenceNumber;
                TCB.SndNxt = packet.AckNumber;

                Status = Status.ESTABLISHED;
            }
        }
        else if (packet._fin)
        {
            Status = Status.CLOSED;
            Serial.WriteString("[TCP] Connection closed! (FIN received on SYN_SENT state).\n");
        }
    }

    /// <summary>
    /// ZehOS patch tcp-synsent-rst, see PATCHES.md: whether an ACK in
    /// SYN_SENT acknowledges our SYN, ISS &lt; ack &lt;= SndNxt in sequence
    /// space (RFC 9293 section 3.10.7.3, SND.UNA equals ISS here).
    /// </summary>
    internal bool IsSynSentAckAcceptable(uint ackNumber)
    {
        return (int)(ackNumber - TCB.ISS) > 0 && (int)(ackNumber - TCB.SndNxt) <= 0;
    }

    /// <summary>
    /// Processes a ESTABLISHED state TCP packet.
    /// </summary>
    public void ProcessEstablished(TcpPacket packet)
    {
        if (packet._ack)
        {
            if (TCB.SndUna < packet.AckNumber && packet.AckNumber <= TCB.SndNxt)
            {
                TCB.SndUna = packet.AckNumber;

                // Update Window Size
                if (TCB.SndWl1 < packet.SequenceNumber || (TCB.SndWl1 == packet.SequenceNumber && TCB.SndWl2 <= packet.AckNumber))
                {
                    TCB.SndWnd = packet.WindowSize;
                    TCB.SndWl1 = packet.SequenceNumber;
                    TCB.SndWl2 = packet.AckNumber;
                }
            }

            // Check for duplicate packet
            if (packet.AckNumber < TCB.SndUna)
            {
                Serial.WriteString("[TCP] Duplicate ACK, ignoring\n");
                return;
            }

            // Something not yet sent
            if (packet.AckNumber > TCB.SndNxt)
            {
                Serial.WriteString("[TCP] ACK for unsent data, sending ACK\n");
                SendEmptyPacket(TcpFlags.ACK);
                return;
            }

            // Data is taken from every segment that carries it, PSH or not: a
            // peer sets PSH on the last segment of a write only. Only the
            // segment that continues the stream is taken, since one after a
            // gap would be appended as if it came next. Every segment is
            // acknowledged, which moves the peer's window on and, after a gap,
            // has it resend from RcvNxt.
            // ZehOS patch tcp-passives-fin, see PATCHES.md: so is a FIN, with
            // data or alone. One after a gap ended the stream early and
            // acknowledged a byte that never came.
            if ((packet.TcpDataLength > 0 || packet._fin) && packet.SequenceNumber != TCB.RcvNxt)
            {
                SendEmptyPacket(TcpFlags.ACK);
                return;
            }

            if (packet.TcpDataLength > 0)
            {
                // ZehOS patch tcp-receive-window, see PATCHES.md: a segment
                // the buffer has no room for is not taken. The window check
                // above already keeps it out while RcvWnd follows the buffer;
                // this guards the limit on its own. The ACK carries the
                // current window, and the peer resends once it opens.
                if (packet.TcpDataLength > ReceiveBufferLimit - _dataLength)
                {
                    SendEmptyPacket(TcpFlags.ACK);
                    return;
                }

                // ZehOS patch tcp-receive-window, see PATCHES.md: RcvNxt
                // moves only once the bytes are stored. AppendToData changes
                // no state when it throws, so the segment is then neither
                // stored nor acknowledged and the peer resends it from RcvNxt;
                // moving RcvNxt first acknowledged bytes that were lost.
                AppendToData(packet.TcpData);

                TCB.RcvNxt += packet.TcpDataLength;

                if (packet._fin)
                {
                    EnterCloseWait();
                }
                else
                {
                    SendEmptyPacket(TcpFlags.ACK);
                }
                return;
            }
            else if (packet._fin)
            {
                EnterCloseWait();
                return;
            }
        }
        if (packet._rst)
        {
            Status = Status.CLOSED;

            Serial.WriteString("[TCP] Connection reset!\n");
        }

        // ZehOS patch tcp-passives-fin, see PATCHES.md: a FIN without ACK is
        // dropped (RFC 9293 section 3.10.7.4), it was taken even after a gap.
    }

    /// <summary>
    /// ZehOS patch tcp-passives-fin, see PATCHES.md: takes the peer's FIN and
    /// acknowledges it. The peer is done sending, this side is not: our FIN
    /// goes out when the owner closes the socket (<see cref="SendFin"/>), so
    /// what it still sends comes before it. It was sent here before, without
    /// the ACK bit the peer needs to accept it, or not at all.
    /// </summary>
    private void EnterCloseWait()
    {
        TCB.RcvNxt++;
        Status = Status.CLOSE_WAIT;
        SendEmptyPacket(TcpFlags.ACK);
    }

    /// <summary>
    /// ZehOS patch tcp-finwait-daten, see PATCHES.md: whether a segment in
    /// FIN_WAIT1 or FIN_WAIT2 carries bytes past RcvNxt. Our FIN goes out only
    /// when the owner closes the socket; Cosmos has no half-close, so nobody
    /// reads these bytes any more. The check is the window check below with
    /// one allowance, as Linux makes it: a segment that starts at RcvNxt
    /// counts at a zero window too. A reader that stopped reading before it
    /// closed leaves the window shut, and the peer's probes would otherwise
    /// only be acknowledged, for as long as it keeps probing. Sequence numbers
    /// are compared modulo 2^32. Without the ACK bit a segment is dropped in
    /// these states (RFC 9293 section 3.10.7.4) and gets no RST either.
    /// </summary>
    internal bool IsNewDataAfterClose(TcpPacket packet)
    {
        if (packet._rst || !packet._ack || packet.TcpDataLength == 0)
        {
            return false;
        }

        uint end = packet.SequenceNumber + (uint)packet.TcpDataLength;
        bool endsPastRcvNxt = (int)(end - TCB.RcvNxt) > 0;
        bool startsInWindow = (int)(packet.SequenceNumber - (TCB.RcvNxt + TCB.RcvWnd)) <= 0;
        return endsPastRcvNxt && startsInWindow;
    }

    /// <summary>
    /// ZehOS patch tcp-finwait-daten, see PATCHES.md: answers bytes after our
    /// FIN with RST and closes. RFC 9293 section 3.6.1 lets a host close both
    /// directions at once (MAY-1) and then wants a RST for data that comes
    /// after the CLOSE (SHOULD-2); Linux does the same. Before, the segment
    /// was neither taken nor acknowledged and the peer resent it for minutes,
    /// holding its socket and a NAT entry. Acknowledging and dropping instead
    /// would have it send the rest of the answer, a whole download, into the
    /// void. The RST takes its sequence number from the segment's ACK field,
    /// which is exactly what the peer expects next, whether our FIN reached
    /// it or not (RFC 5961 checks a RST for that). Status first: the send
    /// pumps the stack, which may hand this connection the next segment.
    /// </summary>
    private void AbortOnDataAfterClose(TcpPacket packet)
    {
        Status = Status.CLOSED;
        SendEmptyPacket(TcpFlags.RST, packet.AckNumber);
    }

    /// <summary>
    /// Process FIN_WAIT1 Status.
    /// </summary>
    public void ProcessFinWait1(TcpPacket packet)
    {
        // ZehOS patch tcp-finwait-daten, see PATCHES.md: a RST closes, it was
        // taken for an ACK. Only the ACK that covers our FIN leads to
        // FIN_WAIT2 or, with the peer's FIN, to TIME_WAIT; one for earlier
        // data did before, and the FIN it still had to acknowledge was then
        // never waited for. A peer's FIN that comes with an ACK short of
        // ours leads to CLOSING (RFC 9293 section 3.10.7.4).
        if (packet._rst)
        {
            Status = Status.CLOSED;
            return;
        }

        if (packet._ack)
        {
            if (TCB.SndUna < packet.AckNumber && packet.AckNumber <= TCB.SndNxt)
            {
                TCB.SndUna = packet.AckNumber;
            }

            bool ourFinAcked = packet.AckNumber == TCB.SndNxt;
            if (packet._fin)
            {
                if (!TakeFin(packet))
                {
                    return;
                }

                if (ourFinAcked)
                {
                    WaitAndClose();
                }
                else
                {
                    Status = Status.CLOSING;
                }
            }
            else if (ourFinAcked)
            {
                Status = Status.FIN_WAIT2;
            }
        }
        else if (packet._fin && TakeFin(packet))
        {
            Status = Status.CLOSING;
        }
    }

    /// <summary>
    /// Process FIN_WAIT2 Status.
    /// </summary>
    public void ProcessFinWait2(TcpPacket packet)
    {
        if (packet._rst)
        {
            Status = Status.CLOSED;

            Serial.WriteString("[TCP] Connection reset in FIN_WAIT2!\n");
        }
        else if (packet._fin && TakeFin(packet))
        {
            WaitAndClose();
        }
    }

    /// <summary>
    /// ZehOS patch tcp-finwait-daten, see PATCHES.md: takes the peer's FIN in
    /// FIN_WAIT1 or FIN_WAIT2 and acknowledges it, if it sits at RcvNxt.
    /// After a gap it is not taken; the ACK carries RcvNxt, so the peer resends
    /// what is missing, which then ends in a RST. Before, a FIN after a gap
    /// was taken and acknowledged a byte that never came (the follow-up task
    /// from tcp-passives-fin). A FIN with data and ACK never reaches here, it
    /// ends in a RST before; one with data but without ACK is dropped (RFC 9293
    /// section 3.10.7.4), it moved RcvNxt by one and left the data out.
    /// </summary>
    /// <returns>Whether the FIN was taken.</returns>
    private bool TakeFin(TcpPacket packet)
    {
        if (packet.TcpDataLength > 0)
        {
            return false;
        }

        if (packet.SequenceNumber != TCB.RcvNxt)
        {
            SendEmptyPacket(TcpFlags.ACK);
            return false;
        }

        TCB.RcvNxt++;
        SendEmptyPacket(TcpFlags.ACK);
        return true;
    }

    /// <summary>
    /// Process CLOSING Status.
    /// </summary>
    public void ProcessClosing(TcpPacket packet)
    {
        if (packet._ack)
        {
            WaitAndClose();
        }
    }

    /// <summary>
    /// Process CLOSE_WAIT and LAST_ACK Status.
    /// </summary>
    public void ProcessCloseWait(TcpPacket packet)
    {
        // ZehOS patch tcp-passives-fin, see PATCHES.md: in CLOSE_WAIT an ACK
        // is for data still being sent, and in LAST_ACK only the one that
        // covers our FIN ends the connection. Any ACK closed it before.
        if (packet._rst)
        {
            Status = Status.CLOSED;
        }
        else if (packet._ack)
        {
            if (TCB.SndUna < packet.AckNumber && packet.AckNumber <= TCB.SndNxt)
            {
                TCB.SndUna = packet.AckNumber;
            }

            if (Status == Status.LAST_ACK && packet.AckNumber == TCB.SndNxt)
            {
                Status = Status.CLOSED;
            }
        }
    }

    #endregion

    #region Utils

    /// <summary>
    /// Simple busy wait (iteration-based for bare metal).
    /// </summary>
    private void SimpleWait(int iterations)
    {
        for (int i = 0; i < iterations * 10000; i++)
        {
            // Busy wait
        }
    }

    /// <summary>
    /// Waits until remote receives an ACKnowledge of its connection termination request.
    /// </summary>
    private void WaitAndClose()
    {
        Serial.WriteString("[TCP] WaitAndClose: entering TIME_WAIT\n");
        Status = Status.TIME_WAIT;

        SimpleWait(300);

        Serial.WriteString("[TCP] WaitAndClose: entering CLOSED\n");
        Status = Status.CLOSED;
    }

    /// <summary>
    /// Waits for a new TCP connection status (with timeout in milliseconds).
    /// </summary>
    public bool WaitStatus(Status status, int timeout)
    {
        int waited = 0;
        while (Status != status && waited < timeout)
        {
            TimerManager.Wait(10);
            waited += 10;
        }
        return Status == status;
    }

    /// <summary>
    /// Waits for a new TCP connection status (blocking).
    /// </summary>
    public bool WaitStatus(Status status)
    {
        while (Status != status)
        {
            TimerManager.Wait(10);
        }
        return true;
    }

    /// <summary>
    /// Waits until the connection leaves the given status (with timeout in milliseconds).
    /// </summary>
    public bool WaitLeaveStatus(Status status, int timeout)
    {
        int waited = 0;
        while (Status == status && waited < timeout)
        {
            TimerManager.Wait(10);
            waited += 10;
        }
        return Status != status;
    }

    /// <summary>
    /// Sends an empty packet. The segment is built from the TCB and queued
    /// under the stack's lock, so the numbers it carries are the ones the
    /// receive path sees next; the queue is pumped after the lock is let go.
    /// </summary>
    public void SendEmptyPacket(TcpFlags flag)
    {
        using (NetworkStackLock.Enter())
        {
            QueuePacket(new TcpPacket(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
                TCB.SndNxt, TCB.RcvNxt, 20, (byte)flag, (ushort)TCB.RcvWnd, 0));
        }

        NetworkStack.Update();
    }

    /// <summary>
    /// Sends an empty packet with the given sequence number, as
    /// <see cref="SendEmptyPacket(TcpFlags)"/> does.
    /// </summary>
    internal void SendEmptyPacket(TcpFlags flag, uint sequenceNumber)
    {
        using (NetworkStackLock.Enter())
        {
            QueuePacket(new TcpPacket(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
                sequenceNumber, TCB.RcvNxt, 20, (byte)flag, (ushort)TCB.RcvWnd, 0));
        }

        NetworkStack.Update();
    }

    /// <summary>
    /// ZehOS patch tcp-passives-fin, see PATCHES.md: closes this side with
    /// one FIN|ACK, from ESTABLISHED to FIN_WAIT1 or, where the peer closed
    /// first, from CLOSE_WAIT to LAST_ACK. In any other state our FIN is out
    /// already or there is nothing to close, and nothing is sent. The status
    /// and the FIN are one step under the stack's lock: the receive path, a
    /// second close and <see cref="TryQueueData"/> see both or neither.
    /// </summary>
    public void SendFin()
    {
        using (NetworkStackLock.Enter())
        {
            if (Status is not (Status.ESTABLISHED or Status.CLOSE_WAIT))
            {
                return;
            }

            Status = Status == Status.ESTABLISHED ? Status.FIN_WAIT1 : Status.LAST_ACK;
            QueuePacket(new TcpPacket(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
                TCB.SndNxt, TCB.RcvNxt, 20, (byte)(TcpFlags.FIN | TcpFlags.ACK), (ushort)TCB.RcvWnd, 0));
        }

        NetworkStack.Update();
    }

    /// <summary>
    /// ZehOS patch tcp-passives-fin, see PATCHES.md: queues one data segment,
    /// unless our FIN is out or the connection is gone. Checked under the
    /// stack's lock for every segment, so none of a send under way takes a
    /// sequence number behind the FIN. The caller pumps the queue.
    /// </summary>
    /// <returns>False when the connection takes no more data; nothing was queued.</returns>
    public bool TryQueueData(byte[] data, TcpFlags flags)
    {
        using (NetworkStackLock.Enter())
        {
            if (Status is not (Status.ESTABLISHED or Status.CLOSE_WAIT))
            {
                return false;
            }

            QueuePacket(new TcpPacket(LocalEndPoint.Address, RemoteEndPoint.Address, LocalEndPoint.Port, RemoteEndPoint.Port,
                TCB.SndNxt, TCB.RcvNxt, 20, (byte)flags, (ushort)TCB.RcvWnd, 0, data));

            // Before the caller's NetworkStack.Update(), as in QueuePacket.
            TCB.SndNxt += (uint)data.Length;
            return true;
        }
    }

    /// <summary>
    /// Queues a TCP packet and moves SndNxt past its SYN or FIN. Under the
    /// stack's lock.
    /// </summary>
    private void QueuePacket(TcpPacket packet)
    {
        packet.Network.Enqueue();

        // Increment SndNxt BEFORE NetworkStack.Update() so that incoming packets
        // processed during Update() see the correct value
        if (packet._syn || packet._fin)
        {
            TCB.SndNxt++;
        }
    }

    /// <summary>
    /// Copies up to <paramref name="destination"/>'s length of the received
    /// bytes into it and consumes them, as one step under the stack's lock.
    /// The receive path appends on the kit worker, under the same lock: a
    /// copy and a consume made apart could read a buffer the worker just
    /// moved, or race its append and lose acknowledged bytes. Any thread.
    /// </summary>
    /// <param name="destination">Where the bytes go.</param>
    /// <returns>How many bytes were copied; zero when none are waiting.</returns>
    public int ReadData(Span<byte> destination)
    {
        int count;
        bool reopened = false;
        using (NetworkStackLock.Enter())
        {
            count = Math.Min(_dataLength, destination.Length);
            if (count > 0)
            {
                _data.AsSpan(_dataOffset, count).CopyTo(destination);
                reopened = ConsumeData(count);
            }
        }

        // ZehOS patch tcp-receive-window, see PATCHES.md: a peer that saw the
        // window close sends nothing until it hears it opened, and otherwise
        // only probes on its persist timer. The window update goes out once,
        // when the read lifts the window past half of TcpWindowSize, after the
        // lock is let go as every send here does.
        if (reopened && Status == Status.ESTABLISHED)
        {
            SendEmptyPacket(TcpFlags.ACK);
        }

        return count;
    }

    /// <summary>
    /// Consumes bytes a reader took from <see cref="Data"/>, unsynchronized
    /// like it: for the hosted tests, while kernel code uses
    /// <see cref="ReadData"/>.
    /// </summary>
    /// <param name="offset">How many bytes were taken.</param>
    public void AdvanceDataOffset(int offset)
    {
        if (offset == 0)
        {
            return;
        }
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, _dataLength);

        ConsumeData(offset);
    }

    /// <summary>
    /// Drops the first <paramref name="count"/> received bytes, at most
    /// <see cref="_dataLength"/>. Once all of them are gone the next append
    /// starts again at the front of the same array. Never throws.
    /// </summary>
    /// <returns>Whether the receive window grew from below half of
    /// <see cref="TcpWindowSize"/> to at least half, so the peer should hear
    /// of it.</returns>
    private bool ConsumeData(int count)
    {
        uint before = TCB.RcvWnd;
        _dataOffset += count;
        _dataLength -= count;
        if (_dataLength == 0)
        {
            _dataOffset = 0;
        }

        UpdateRcvWnd();
        return before < TcpWindowSize / 2 && TCB.RcvWnd >= TcpWindowSize / 2;
    }

    /// <summary>
    /// ZehOS patch tcp-receive-window, see PATCHES.md: sets the advertised
    /// window to the free room below <see cref="ReceiveBufferLimit"/>, at most
    /// <see cref="TcpWindowSize"/>. Its right edge (RcvNxt + RcvWnd) never
    /// moves back: an append moves RcvNxt up by what it takes off the window.
    /// Under the stack's lock wherever the buffer changes.
    /// </summary>
    private void UpdateRcvWnd()
    {
        TCB.RcvWnd = (uint)Math.Clamp(ReceiveBufferLimit - _dataLength, 0, TcpWindowSize);
    }

    /// <summary>
    /// Appends bytes to <see cref="_data"/>. Called by the receive path, under
    /// the stack's lock, so a reader's <see cref="ReadData"/> never sees it
    /// half-done.
    /// </summary>
    internal void AppendToData(ReadOnlySpan<byte> other)
    {
        if (other.Length == 0)
        {
            return;
        }

        Span<byte> target;
        // if new data fits into existing buffer, then no need to allocate a new one and write there
        // just append to existing buffer
        if (_dataOffset + _dataLength + other.Length <= _data.Length)
        {
            target = _data.AsSpan(_dataOffset + _dataLength);
            other.CopyTo(target);
            _dataLength += other.Length;
            UpdateRcvWnd();
            return;
        }

        // _dataLength already excludes the bytes a reader consumed, so the
        // live data is _dataLength bytes from _dataOffset. When the array
        // holds them plus the new bytes, they move to its front (CopyTo
        // copies overlapping spans correctly); otherwise they move to an array
        // twice as large, which keeps the copies linear in the bytes received.
        // ZehOS patch tcp-receive-window, see PATCHES.md: the doubling stops at
        // ReceiveBufferLimit, which the receive path keeps the data under.
        int requiredLength = _dataLength + other.Length;
        byte[] result = requiredLength <= _data.Length
            ? _data
            : new byte[Math.Max(requiredLength, Math.Min(_data.Length * 2, ReceiveBufferLimit))];
        _data.AsSpan(_dataOffset, _dataLength).CopyTo(result);
        target = result.AsSpan(_dataLength);
        other.CopyTo(target);

        _data = result;
        _dataOffset = 0;
        _dataLength = requiredLength;
        UpdateRcvWnd();
    }

    internal bool Equals(ushort localPort, ushort remotePort, Address localIp, Address remoteIp)
    {
        return LocalEndPoint.Port.Equals(localPort) && RemoteEndPoint.Port.Equals(remotePort) &&
               LocalEndPoint.Address.Equals(localIp) && RemoteEndPoint.Address.Equals(remoteIp);
    }

    #endregion

    /// <summary>
    /// Drops the receive buffer.
    /// </summary>
    public void Dispose()
    {
        // The buffer is dropped under the stack's lock: the kit worker
        // appends under it, and between the three stores it would find the
        // empty array with the old offset and length.
        using (NetworkStackLock.Enter())
        {
            _data = [];
            _dataOffset = 0;
            _dataLength = 0;
        }
    }
}
