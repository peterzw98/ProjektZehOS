using System.Runtime.CompilerServices;
using Cosmos.Build.API.Attributes;
using Cosmos.Kernel.System.Network.Protocols.Tcp;

namespace ProjektZeh.Network;

#pragma warning disable COSMOS0002, NAOT0007 // Versionsgebundene Korrektur an Cosmos' TCP-Zustandsautomaten.
/// <summary>
/// #990: Schließt die Gegenstelle zuerst, beendet Cosmos 3.0.97-zehos.6-smp.22 die Verbindung ohne gültiges FIN: Nach einem einzelnen FIN
/// (WaitAndClose) schickt es keines, nach einem FIN am letzten Datensegment eines ohne ACK-Bit, das die Gegenstelle verwirft (RFC 9293,
/// 3.10.7.4). Ein Vermittler behält seinen Socket dann in CLOSE-WAIT. Die VMware-NAT überlebt die VM und hat 1024 Dateideskriptoren; sind sie
/// verbraucht, vermittelt sie auch kein DNS mehr.
/// </summary>
/// <remarks>
/// Cosmos ruft SimpleWait nur im Empfangsweg auf, unter der Sperre des Netzstapels, nachdem es das FIN der Gegenstelle bestätigt hat. Dort geht
/// das eigene FIN hinaus, falls es fehlt; die Zustände setzt Cosmos (Status ist intern und von hier nicht erreichbar). Die leere Schleife
/// entfällt, sie hielt nur den Empfang auf. Grenze: Ein verlorenes FIN wird nicht wiederholt, Cosmos hat keine Sendewiederholung.
/// </remarks>
// shortcut: gilt für den Cosmos-Stand oben; entfernen, sobald TcpConnection beim passiven Schließen selbst FIN|ACK sendet.
[Plug(TargetName = "Cosmos.Kernel.System.Network.Protocols.Tcp.TcpConnection")]
public static class CosmosTcpClosePlug
{
    // Nur Weiterleitung mit Grundtypen: Cosmos kopiert diese Rümpfe nach Cosmos.Kernel.System. Ein Typ von dort im Rumpf ergäbe einen Verweis
    // der Bibliothek auf sich selbst, und der Bau bricht ab ("reference each other in a cycle").
    [PlugMember]
    public static void SendEmptyPacket(object aThis, TcpFlags flag) => CosmosTcpClose.Send(aThis, (byte)flag);

    [PlugMember]
    public static void SimpleWait(object aThis, int iterations) => CosmosTcpClose.SendFin(aThis);
}

public static class CosmosTcpClose
{
    private const string Connection = "Cosmos.Kernel.System.Network.Protocols.Tcp.TcpConnection, Cosmos.Kernel.System";
    private const string ControlBlock = "Cosmos.Kernel.System.Network.Protocols.Tcp.TransmissionControlBlock, Cosmos.Kernel.System";

    // Cosmos sendet nie dringende Daten: Das Feld SndUp bleibt 0 und merkt sich hier, dass das eigene FIN draußen ist.
    private const uint FinSent = 1;

    public static void SendFin(object connection) => Send(connection, (byte)TcpFlags.FIN);

    public static void Send(object connection, byte flags)
    {
        var flag = (TcpFlags)flags;
        object block = GetControlBlock(connection);
        if ((flag & TcpFlags.FIN) != 0)
        {
            if (GetUrgent(block) == FinSent)
            {
                return;
            }

            SetUrgent(block, FinSent);
            flag |= TcpFlags.ACK;
        }

        SendWithSequence(connection, flag, GetNext(block));
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SendEmptyPacket")]
    private static extern void SendWithSequence([UnsafeAccessorType(Connection)] object connection, TcpFlags flag, uint sequenceNumber);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_TCB")]
    [return: UnsafeAccessorType(ControlBlock)]
    private static extern object GetControlBlock([UnsafeAccessorType(Connection)] object connection);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_SndNxt")]
    private static extern uint GetNext([UnsafeAccessorType(ControlBlock)] object block);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_SndUp")]
    private static extern uint GetUrgent([UnsafeAccessorType(ControlBlock)] object block);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_SndUp")]
    private static extern void SetUrgent([UnsafeAccessorType(ControlBlock)] object block, uint value);
}
#pragma warning restore COSMOS0002, NAOT0007
