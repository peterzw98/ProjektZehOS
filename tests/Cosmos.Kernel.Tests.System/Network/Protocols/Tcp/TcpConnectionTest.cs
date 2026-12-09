// This code is licensed under the BSD 3-Clause license (see LICENSE for details)

using System.Reflection;
using Cosmos.Kernel.HAL.Devices.Network;
using Cosmos.Kernel.System.Network;
using Cosmos.Kernel.System.Network.Protocols.Arp;
using Cosmos.Kernel.System.Network.Protocols.Tcp;
using NUnit.Framework;

namespace Cosmos.Kernel.Tests.System.Network.Protocols.Tcp;

public class TcpConnectionTest
{
    private TcpConnection _target = null!;

    [SetUp]
    public void Setup()
    {
        _target = TcpConnection.CreateConnection(0, 0, new Address4(1, 2, 3, 4), new Address4(1, 2, 3, 4));
    }

    [TestFixture]
    public class AppendToData : TcpConnectionTest
    {
        [Test]
        public void WhenBothData_AndOtherAreEmpty_DataIsEmpty()
        {
            _target.AppendToData([]);

            Assert.That(_target.Data.Length, Is.EqualTo(0));
        }

        [Test]
        public void WhenDataIsNotEmpty_AndOtherIsEmpty_DataDoesNotChange()
        {
            _target.AppendToData([0, 1]);

            _target.AppendToData([]);

            Assert.That(_target.Data.ToArray(), Is.EquivalentTo([0, 1]));
        }

        [Test]
        public void WhenDataIsNotEmpty_AndOtherIsNotEmpty_OtherIsAppendedToData()
        {
            _target.AppendToData([0, 1]);

            _target.AppendToData([2, 3]);

            Assert.That(_target.Data.ToArray(), Is.EquivalentTo([0, 1, 2, 3]));
        }

        [Test]
        public void WhenPartOfDataWasRead_AndOtherIsAppended_TheUnreadDataIsKept()
        {
            _target.AppendToData([0, 1, 2, 3]);
            _target.AdvanceDataOffset(3);

            _target.AppendToData([4, 5]);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(new byte[] { 3, 4, 5 }));
        }

        [Test]
        public void WhenPartOfDataWasRead_AndOtherOutgrowsTheBuffer_TheUnreadDataIsKept()
        {
            _target.AppendToData([0, 1, 2, 3]);
            _target.AdvanceDataOffset(3);

            byte[] other = Enumerable.Range(4, 100).Select(i => (byte)i).ToArray();
            _target.AppendToData(other);

            byte[] expected = [3, .. other];
            Assert.That(_target.Data.ToArray(), Is.EqualTo(expected));
        }

        [Test]
        public void WhenAllDataWasRead_AndOtherIsAppended_OnlyOtherIsKept()
        {
            _target.AppendToData([0, 1, 2]);
            _target.AdvanceDataOffset(3);

            _target.AppendToData([3, 4]);

            Assert.That(_target.Data.ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
        }
    }

    [TestFixture]
    public class AdvanceDataOffset : TcpConnectionTest
    {
        [Test]
        public void WhenAdvancingByZero_NoChangesAreMade()
        {
            _target.AppendToData([0, 1]);

            _target.AdvanceDataOffset(0);

            Assert.That(_target.Data.ToArray(), Is.EquivalentTo([0, 1]));
        }

        [Test]
        public void WhenAdvancingByOneAndLengthIsTwo_OnlyLastElementRemains()
        {
            _target.AppendToData([0, 1]);

            _target.AdvanceDataOffset(1);

            Assert.That(_target.Data.ToArray(), Is.EquivalentTo([1]));
        }
        [Test]
        public void WhenAdvancingByTwoAndLengthIsTwo_DataLengthIsZero()
        {
            _target.AppendToData([0, 1]);

            _target.AdvanceDataOffset(2);

            Assert.That(_target.Data.Length, Is.Zero);
        }
    }

    // ZehOS patch tcp-receive-window: das angebotene Fenster folgt dem freien Puffer.
    [TestFixture]
    public class ReceiveWindow : TcpConnectionTest
    {
        [Test]
        public void WhileTheBufferHasRoom_TheWindowIsTheFullWindowSize()
        {
            _target.AppendToData(new byte[1000]);

            Assert.That(_target.TCB.RcvWnd, Is.EqualTo((uint)TcpConnection.TcpWindowSize));
        }

        [Test]
        public void NearTheLimit_TheWindowIsTheFreeRoom()
        {
            _target.AppendToData(new byte[TcpConnection.ReceiveBufferLimit - 1000]);

            Assert.That(_target.TCB.RcvWnd, Is.EqualTo(1000u));
        }

        [Test]
        public void AtTheLimit_TheWindowIsZero_AndReadingOpensIt()
        {
            _target.AppendToData(new byte[TcpConnection.ReceiveBufferLimit]);
            Assert.That(_target.TCB.RcvWnd, Is.Zero);

            _target.AdvanceDataOffset(TcpConnection.TcpWindowSize / 2);

            Assert.That(_target.TCB.RcvWnd, Is.EqualTo((uint)(TcpConnection.TcpWindowSize / 2)));
        }

        [Test]
        public void ReadDataOpensTheWindow_AndKeepsTheBytes()
        {
            byte[] sent = Enumerable.Range(0, TcpConnection.ReceiveBufferLimit).Select(i => (byte)i).ToArray();
            _target.AppendToData(sent);

            byte[] read = new byte[TcpConnection.TcpWindowSize];
            int count = _target.ReadData(read);

            Assert.That(count, Is.EqualTo(read.Length));
            Assert.That(read, Is.EqualTo(sent.AsSpan(0, read.Length).ToArray()));
            Assert.That(_target.TCB.RcvWnd, Is.EqualTo((uint)TcpConnection.TcpWindowSize));
        }
    }

    // ZehOS patch tcp-synsent-rst: ein RST in SYN_SENT zaehlt nur mit einem ACK,
    // das unser SYN bestaetigt (ISS < ack <= SndNxt, RFC 9293 3.10.7.3). Der
    // Zweig selbst protokolliert ueber Serial und laeuft nur im Testkern
    // (TCP_ConnectRefused); hier die Grenzen der Pruefung, auch ueber den Ueberlauf.
    [TestFixture]
    public class SynSentAck : TcpConnectionTest
    {
        [TestCase(1000u, 1001u, 1001u, ExpectedResult = true)]
        [TestCase(1000u, 1001u, 1000u, ExpectedResult = false)]
        [TestCase(1000u, 1001u, 1002u, ExpectedResult = false)]
        [TestCase(1000u, 1001u, 0u, ExpectedResult = false)]
        [TestCase(uint.MaxValue, 0u, 0u, ExpectedResult = true)]
        [TestCase(uint.MaxValue, 0u, uint.MaxValue, ExpectedResult = false)]
        [TestCase(uint.MaxValue, 0u, 1u, ExpectedResult = false)]
        public bool AcceptsOnlyAnAckOfOurSyn(uint iss, uint sndNxt, uint ack)
        {
            _target.Status = Status.SYN_SENT;
            _target.TCB.ISS = iss;
            _target.TCB.SndUna = iss;
            _target.TCB.SndNxt = sndNxt;

            return _target.IsSynSentAckAcceptable(ack);
        }
    }

    // Baut Segmente ueber die experimentelle Paketnaht (TcpPacket, TcpFlags).
#pragma warning disable COSMOS0002
    // ZehOS patch tcp-receive-window: der Empfangsweg ueber ReceiveData, also
    // Fensterpruefung und ProcessEstablished. Die Gegenstelle ist eine Adresse,
    // zu der der Host keine Schnittstelle hat; die ACKs, die der Weg sendet,
    // werden deshalb nicht eingereiht, und der Test sieht nur den Zustand.
    [TestFixture]
    public class ReceivePath : TcpConnectionTest
    {
        private const uint PeerSequence = 1000;
        private const uint OwnSequence = 500;

        [SetUp]
        public void Established()
        {
            _target.Status = Status.ESTABLISHED;
            _target.TCB.RcvNxt = PeerSequence;
            _target.TCB.SndUna = OwnSequence;
            _target.TCB.SndNxt = OwnSequence;
            _target.TCB.RcvWnd = TcpConnection.TcpWindowSize;
        }

        // Ein Datensegment der Gegenstelle, wie der Empfangsweg es parst.
        private TcpPacket Segment(uint sequenceNumber, int length)
        {
            byte[] data = Enumerable.Range(0, length).Select(i => (byte)i).ToArray();
            TcpPacket built = new(_target.RemoteEndPoint.Address, _target.LocalEndPoint.Address,
                _target.RemoteEndPoint.Port, _target.LocalEndPoint.Port, sequenceNumber, OwnSequence, 20,
                (byte)(TcpFlags.ACK | TcpFlags.PSH), TcpConnection.TcpWindowSize, 0, data);
            return new TcpPacket(built.Network);
        }

        [Test]
        public void AnInOrderSegment_IsStored_AndRcvNxtMovesPastIt()
        {
            _target.ReceiveData(Segment(PeerSequence, 100));

            Assert.That(_target.DataLength, Is.EqualTo(100));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(PeerSequence + 100));
        }

        // Steht fuer den Fall aus E5-O: Im Kernel liefert eine gescheiterte
        // Allokation null, und AppendToData wirft, bevor es Zustand aendert.
        // Auf dem Host scheitert keine Allokation; ein Puffer null wirft an
        // derselben Stelle (vor jeder Aenderung) und ist ohne Testnaht im Kernel.
        [Test]
        public void WhenAppendingThrows_RcvNxtStays_SoTheBytesAreNotAcknowledged()
        {
            typeof(TcpConnection).GetField("_data", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(_target, null);

            Assert.Throws<NullReferenceException>(() => _target.ReceiveData(Segment(PeerSequence, 100)));

            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(PeerSequence));
            Assert.That(_target.DataLength, Is.Zero);
        }

        [Test]
        public void ASegmentEndingAtTheWindowsEdge_IsTaken()
        {
            _target.AppendToData(new byte[TcpConnection.ReceiveBufferLimit - 1000]);
            Assert.That(_target.TCB.RcvWnd, Is.EqualTo(1000u));

            _target.ReceiveData(Segment(PeerSequence, 1000));

            Assert.That(_target.DataLength, Is.EqualTo(TcpConnection.ReceiveBufferLimit));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(PeerSequence + 1000));
            Assert.That(_target.TCB.RcvWnd, Is.Zero);
        }

        // Die Grenze haelt auch ohne das Fenster: RcvWnd wird hier von Hand
        // weiter gesetzt, als der Puffer Platz hat.
        [Test]
        public void ASegmentTheBufferHasNoRoomFor_IsNotTaken_EvenInsideTheWindow()
        {
            _target.AppendToData(new byte[TcpConnection.ReceiveBufferLimit - 100]);
            _target.TCB.RcvWnd = TcpConnection.TcpWindowSize;

            _target.ReceiveData(Segment(PeerSequence, 200));

            Assert.That(_target.DataLength, Is.EqualTo(TcpConnection.ReceiveBufferLimit - 100));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(PeerSequence));
        }
    }

    // ZehOS patch tcp-passives-fin: wer wann sein FIN schickt. Eine Netzkarte
    // aus dem Test nimmt die Segmente ab; geprueft wird, was auf der Leitung laege.
    [TestFixture]
    public class Close : TcpConnectionTest
    {
        private const uint PeerSequence = 1000;
        private const uint OwnSequence = 500;
        private const TcpFlags FinAck = TcpFlags.FIN | TcpFlags.ACK;

        private static readonly Address4 s_local = new(10, 0, 2, 15);
        private static readonly Address4 s_peer = new(10, 0, 2, 2);

        private CapturingDevice _device = null!;

        [SetUp]
        public void Established()
        {
            _device = new CapturingDevice();
            NetworkStack.AddressMap[s_local] = _device;
            IPConfig.Set(_device, new IPConfig(s_local, new Address4(255, 255, 255, 0), s_peer));
            ArpCache.Update(s_peer, _device.MacAddress);

            _target = TcpConnection.CreateConnection(50000, 80, s_local, s_peer);
            _target.Status = Status.ESTABLISHED;
            _target.TCB.RcvNxt = PeerSequence;
            _target.TCB.SndUna = OwnSequence;
            _target.TCB.SndNxt = OwnSequence;
            _target.TCB.RcvWnd = TcpConnection.TcpWindowSize;
        }

        [TearDown]
        public void RemoveDevice()
        {
            TcpConnection.RemoveConnection(_target);
            NetworkStack.RemoveAllConfigIP();
            ArpCache.Cache?.Remove(s_peer);
        }

        private void Receive(uint sequenceNumber, uint ackNumber, TcpFlags flags, int length = 0)
        {
            TcpPacket built = length == 0
                ? new(s_peer, s_local, 80, 50000, sequenceNumber, ackNumber, 20, (byte)flags, TcpConnection.TcpWindowSize, 0)
                : new(s_peer, s_local, 80, 50000, sequenceNumber, ackNumber, 20, (byte)flags, TcpConnection.TcpWindowSize, 0, new byte[length]);
            _target.ReceiveData(new TcpPacket(built.Network));
        }

        private void AssertSent(params (uint Sequence, uint Ack, TcpFlags Flags)[] expected)
        {
            Assert.That(_device.Sent.Select(p => (p.SequenceNumber, p.AckNumber, (TcpFlags)p.FlagBits)), Is.EqualTo(expected));
        }

        [TestCase(0)]
        [TestCase(100)]
        public void WhenThePeerClosesFirst_OurFinGoesOutOnClose_OnceAndWithAck(int length)
        {
            uint rcvNxt = PeerSequence + (uint)length + 1;

            Receive(PeerSequence, OwnSequence, FinAck, length);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSE_WAIT));
            Assert.That(_target.DataLength, Is.EqualTo(length));
            AssertSent((OwnSequence, rcvNxt, TcpFlags.ACK));

            _target.SendFin();
            _target.SendFin();

            Assert.That(_target.Status, Is.EqualTo(Status.LAST_ACK));
            AssertSent((OwnSequence, rcvNxt, TcpFlags.ACK), (OwnSequence, rcvNxt, FinAck));

            // Ein ACK, das unser FIN noch nicht deckt, beendet nichts.
            Receive(rcvNxt, OwnSequence, TcpFlags.ACK);
            Assert.That(_target.Status, Is.EqualTo(Status.LAST_ACK));

            Receive(rcvNxt, OwnSequence + 1, TcpFlags.ACK);
            Assert.That(_target.Status, Is.EqualTo(Status.CLOSED));
            Assert.That(_device.Sent, Has.Count.EqualTo(2));
        }

        [Test]
        public void DataOfASendUnderWay_GoesBeforeOurFin_NeverBehindIt()
        {
            Assert.That(_target.TryQueueData(new byte[10], TcpFlags.ACK), Is.True);
            NetworkStack.Update();
            Receive(PeerSequence, OwnSequence, FinAck);

            Assert.That(_target.TryQueueData(new byte[20], TcpFlags.ACK), Is.True);
            NetworkStack.Update();
            Receive(PeerSequence + 1, OwnSequence + 30, TcpFlags.ACK);
            Assert.That(_target.Status, Is.EqualTo(Status.CLOSE_WAIT));
            Assert.That(_target.TCB.SndUna, Is.EqualTo(OwnSequence + 30));

            _target.SendFin();
            Assert.That(_target.TryQueueData(new byte[30], TcpFlags.ACK), Is.False);
            NetworkStack.Update();

            AssertSent(
                (OwnSequence, PeerSequence, TcpFlags.ACK),
                (OwnSequence + 10, PeerSequence + 1, TcpFlags.ACK),
                (OwnSequence + 10, PeerSequence + 1, TcpFlags.ACK),
                (OwnSequence + 30, PeerSequence + 1, FinAck));
        }

        // Ein anderer Thread pumpt gerade: Daten und FIN liegen zusammen in der
        // Warteschlange und muessen in ihrer Reihenfolge hinaus.
        [Test]
        public void DataAndFinQueuedTogether_LeaveInOrder()
        {
            Assert.That(_target.TryQueueData(new byte[10], TcpFlags.ACK), Is.True);
            Assert.That(_target.TryQueueData(new byte[20], TcpFlags.ACK), Is.True);
            _target.SendFin();

            AssertSent(
                (OwnSequence, PeerSequence, TcpFlags.ACK),
                (OwnSequence + 10, PeerSequence, TcpFlags.ACK),
                (OwnSequence + 30, PeerSequence, FinAck));
        }

        [Test]
        public void AFinWithoutAck_IsDropped()
        {
            Receive(PeerSequence, 0, TcpFlags.FIN);

            Assert.That(_target.Status, Is.EqualTo(Status.ESTABLISHED));
            Assert.That(_device.Sent, Is.Empty);
        }

        // FIN der Gegenstelle ohne ACK-Bit: CLOSING; mit ACK beendet der Zweig
        // ueber Serial, das nur im Kernel laeuft.
        [Test]
        public void WhenBothCloseAtOnce_OnlyOneFinGoesOut()
        {
            _target.SendFin();
            Assert.That(_target.Status, Is.EqualTo(Status.FIN_WAIT1));

            Receive(PeerSequence, 0, TcpFlags.FIN);
            _target.SendFin();

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSING));
            AssertSent((OwnSequence, PeerSequence, FinAck), (OwnSequence + 1, PeerSequence + 1, TcpFlags.ACK));
        }

        [Test]
        public void AFinAfterAGap_IsNotTaken()
        {
            Receive(PeerSequence + 100, OwnSequence, FinAck);

            Assert.That(_target.Status, Is.EqualTo(Status.ESTABLISHED));
            AssertSent((OwnSequence, PeerSequence, TcpFlags.ACK));
        }

        // ZehOS patch tcp-serielle-zeile: vor und hinter dem Fenster.
        [TestCase(PeerSequence - 100)]
        [TestCase(PeerSequence + TcpConnection.TcpWindowSize + 1)]
        public void ASegmentOutsideTheWindow_IsAnsweredWithOneAck_AResetWithNone(uint sequenceNumber)
        {
            Receive(sequenceNumber, OwnSequence, TcpFlags.RST);

            Assert.That(_device.Sent, Is.Empty);

            Receive(sequenceNumber, OwnSequence, TcpFlags.ACK, 100);

            Assert.That(_target.Status, Is.EqualTo(Status.ESTABLISHED));
            Assert.That(_target.DataLength, Is.Zero);
            AssertSent((OwnSequence, PeerSequence, TcpFlags.ACK));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AResetWhileClosing_ClosesTheConnection(bool finSent)
        {
            _target.Status = finSent ? Status.LAST_ACK : Status.CLOSE_WAIT;

            Receive(PeerSequence, 0, TcpFlags.RST);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSED));
            Assert.That(_device.Sent, Is.Empty);
        }

        // ZehOS patch tcp-finwait-daten: Daten nach unserem FIN liest niemand
        // mehr (Cosmos kennt kein halbes Schliessen). Sie werden mit RST
        // beantwortet, dessen Folgenummer das ACK des Segments ist; vorher
        // blieben sie unbestaetigt, und der Server wiederholte sie minutenlang.
        [TestCase(false, 0)]
        [TestCase(true, 0)]
        [TestCase(false, 50)]
        public void DataAfterOurFin_IsAnsweredWithReset(bool finAcked, int unread)
        {
            if (unread > 0)
            {
                Receive(PeerSequence, OwnSequence, TcpFlags.ACK, unread);
            }

            uint rcvNxt = PeerSequence + (uint)unread;
            _device.Sent.Clear();
            _target.SendFin();
            if (finAcked)
            {
                Receive(rcvNxt, OwnSequence + 1, TcpFlags.ACK);
                Assert.That(_target.Status, Is.EqualTo(Status.FIN_WAIT2));
            }

            uint peerAck = finAcked ? OwnSequence + 1 : OwnSequence;
            Receive(rcvNxt, peerAck, TcpFlags.ACK | TcpFlags.PSH, 1460);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSED));
            AssertSent((OwnSequence, rcvNxt, FinAck), (peerAck, rcvNxt, TcpFlags.RST));
        }

        // Ein Leser, der vor dem Schliessen aufgehoert hat, laesst das Fenster
        // zu. Auch die Fensterproben der Gegenstelle enden im RST, sonst
        // bekaeme sie nur ACKs mit Fenster 0 und probte weiter.
        [Test]
        public void DataAtAZeroWindowAfterOurFin_IsAnsweredWithReset()
        {
            _target.SendFin();
            _target.TCB.RcvWnd = 0;

            Receive(PeerSequence, OwnSequence + 1, TcpFlags.ACK, 1);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSED));
            AssertSent((OwnSequence, PeerSequence, FinAck), (OwnSequence + 1, PeerSequence, TcpFlags.RST));
        }

        // Ueberlappt ein wiederholtes Segment RcvNxt, sind seine hinteren Bytes neu.
        [Test]
        public void ASegmentReachingPastRcvNxt_IsNewData()
        {
            _target.SendFin();

            Receive(PeerSequence - 10, OwnSequence + 1, TcpFlags.ACK, 20);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSED));
        }

        // Ein Duplikat schon empfangener Bytes ist nichts Neues und laeuft
        // weiter ueber die Fensterpruefung (ACK); deren Zweig protokolliert
        // ueber Serial, deshalb hier nur die Grenzen der Pruefung, auch ueber
        // den Ueberlauf der Folgenummern.
        [TestCase(1000u, 100u, 1000u, 1, ExpectedResult = true)]
        [TestCase(1000u, 100u, 900u, 100, ExpectedResult = false)]
        [TestCase(1000u, 100u, 900u, 101, ExpectedResult = true)]
        [TestCase(1000u, 100u, 1100u, 1, ExpectedResult = true)]
        [TestCase(1000u, 100u, 1101u, 1, ExpectedResult = false)]
        [TestCase(1000u, 0u, 1000u, 1, ExpectedResult = true)]
        [TestCase(uint.MaxValue, 100u, uint.MaxValue - 9, 20, ExpectedResult = true)]
        [TestCase(uint.MaxValue, 100u, 50u, 1, ExpectedResult = true)]
        [TestCase(10u, 100u, uint.MaxValue - 9, 20, ExpectedResult = false)]
        public bool WhatCountsAsNewData(uint rcvNxt, uint rcvWnd, uint sequence, int length)
        {
            _target.TCB.RcvNxt = rcvNxt;
            _target.TCB.RcvWnd = rcvWnd;
            TcpPacket built = new(s_peer, s_local, 80, 50000, sequence, OwnSequence, 20, (byte)TcpFlags.ACK,
                TcpConnection.TcpWindowSize, 0, new byte[length]);

            return _target.IsNewDataAfterClose(new TcpPacket(built.Network));
        }

        // Ohne ACK-Bit wird ein Segment in FIN_WAIT verworfen (RFC 9293 3.10.7.4), auch ohne RST.
        [Test]
        public void DataWithoutAckAfterOurFin_IsDropped()
        {
            _target.SendFin();
            Receive(PeerSequence, OwnSequence + 1, TcpFlags.ACK);

            Receive(PeerSequence, 0, TcpFlags.PSH | TcpFlags.FIN, 10);

            Assert.That(_target.Status, Is.EqualTo(Status.FIN_WAIT2));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(PeerSequence));
            AssertSent((OwnSequence, PeerSequence, FinAck));
        }

        // Nur das ACK, das unser FIN deckt, fuehrt nach FIN_WAIT2; eines fuer
        // fruehere Daten tat es vorher auch.
        [Test]
        public void OnlyTheAckOfOurFin_LeadsToFinWait2()
        {
            Assert.That(_target.TryQueueData(new byte[10], TcpFlags.ACK), Is.True);
            _target.SendFin();

            Receive(PeerSequence, OwnSequence + 10, TcpFlags.ACK);
            Assert.That(_target.Status, Is.EqualTo(Status.FIN_WAIT1));
            Assert.That(_target.TCB.SndUna, Is.EqualTo(OwnSequence + 10));

            Receive(PeerSequence, OwnSequence + 11, TcpFlags.ACK);
            Assert.That(_target.Status, Is.EqualTo(Status.FIN_WAIT2));
        }

        // Das FIN der Gegenstelle mit einem ACK vor unserem FIN: beide
        // schliessen zugleich, es geht nach CLOSING statt nach TIME_WAIT.
        [Test]
        public void APeerFinNotAckingOurs_LeadsToClosing()
        {
            _target.SendFin();

            Receive(PeerSequence, OwnSequence, FinAck);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSING));
            AssertSent((OwnSequence, PeerSequence, FinAck), (OwnSequence + 1, PeerSequence + 1, TcpFlags.ACK));
        }

        // Folgeaufgabe aus tcp-passives-fin: ein FIN nach einer Luecke wird
        // auch in FIN_WAIT1 und FIN_WAIT2 nicht angenommen.
        [TestCase(false)]
        [TestCase(true)]
        public void AFinAfterAGapAfterOurFin_IsNotTaken(bool finAcked)
        {
            _target.SendFin();
            if (finAcked)
            {
                Receive(PeerSequence, OwnSequence + 1, TcpFlags.ACK);
            }

            Receive(PeerSequence + 100, OwnSequence + 1, FinAck);

            Assert.That(_target.Status, Is.EqualTo(finAcked ? Status.FIN_WAIT2 : Status.FIN_WAIT1));
            Assert.That(_target.TCB.RcvNxt, Is.EqualTo(PeerSequence));
            AssertSent((OwnSequence, PeerSequence, FinAck), (OwnSequence + 1, PeerSequence, TcpFlags.ACK));
        }

        // FIN_WAIT2 protokolliert sein RST ueber Serial, das nur im Kernel laeuft.
        [Test]
        public void AResetInFinWait1_ClosesTheConnection()
        {
            _target.SendFin();

            Receive(PeerSequence, OwnSequence + 1, TcpFlags.RST | TcpFlags.ACK);

            Assert.That(_target.Status, Is.EqualTo(Status.CLOSED));
            AssertSent((OwnSequence, PeerSequence, FinAck));
        }

        private sealed class CapturingDevice : INetworkDevice
        {
            public List<TcpPacket> Sent { get; } = [];
            public MacAddress MacAddress { get; } = new([0x52, 0x54, 0, 1, 2, 3]);
            public bool LinkUp => true;
            public bool Ready => true;
            public string Name => "test";
            public PacketReceivedHandler? OnPacketReceived { get; set; }

            public bool Send(byte[] data, int length)
            {
                Sent.Add(new TcpPacket(data.AsSpan(0, length).ToArray()));
                return true;
            }

            public void Initialize() { }
            public void Enable() { }
            public void Disable() { }
        }
    }
#pragma warning restore COSMOS0002
}
