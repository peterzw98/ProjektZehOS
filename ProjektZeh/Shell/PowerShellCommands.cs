using System;
using ProjektZeh.Shared;

namespace ProjektZeh.Shell;

/// <summary>
/// Neustart und Ausschalten nach erfolgreicher Vorbereitung der Datentraeger. <c>--force</c> reicht <c>prepare</c> nur durch: Es
/// uebergeht dort allein ungesicherte Ruecknahmen von Freigaben; meldet <c>prepare</c> dabei einen Verlust, steht er vor der Aktion in der Shell.
/// </summary>
/// <param name="restore">Root-Profil (7b): nimmt die Vorbereitung zurueck, wenn nach ihr nicht ausgeschaltet wurde.</param>
internal sealed class PowerShellCommands(Func<bool, Action<string>, ResultErr> prepare, Action reboot, Action shutdown, Func<ResultErr>? restore = null)
{
    public ShellCommand[] Commands { get; } =
    [
        new("reboot", "reboot [--force]", "Startet ZehOS neu; --force geht trotz nicht speicherbarer Freigaberuecknahmen weiter (sie gehen verloren).", true,
            (arguments, output) => Execute("reboot [--force]", arguments, prepare, restore, reboot, "ZehOS wird neu gestartet.", output)),
        new("shutdown", "shutdown [--force]", "Schaltet den Rechner aus; --force geht trotz nicht speicherbarer Freigaberuecknahmen weiter (sie gehen verloren).", true,
            (arguments, output) => Execute("shutdown [--force]", arguments, prepare, restore, shutdown, "ZehOS wird ausgeschaltet.", output))
    ];

    /// <summary>Ausschalten ohne Befehlsrechtepruefung, fuer den verlorenen Muenzwurf; gleiche Vorbereitung wie <c>shutdown</c>.</summary>
    public ResultErr ShutdownNow(ITextOutput output) =>
        Execute("shutdown", [], prepare, restore, shutdown, "ZehOS wird ausgeschaltet.", output);

    private static ResultErr Execute(string usage, string[] arguments, Func<bool, Action<string>, ResultErr> prepare, Func<ResultErr>? restore,
        Action powerAction, string message, ITextOutput output)
    {
        if (arguments.Length > 1 || arguments.Length == 1 && arguments[0] != "--force")
            return ResultErr.CreateFailure(ResultCode.InvalidArgument, $"cause='InvalidArguments' message='Verwendung: {usage}'");
        string? loss = null;
        ResultErr result;
        try { result = prepare(arguments.Length == 1, text => loss = text); }
        catch (Exception exception) { return ResultErr.CreateFromException(exception); }
        if (!result.IsOK()) return result;
        if (loss != null) output.WriteLine(loss);

        // Ab hier ist vorbereitet (Root sauber markiert, Schreiber gesperrt); jeder Rueckweg muss zuruecknehmen (Review 7b P2-1).
        ResultErr failure;
        try
        {
            output.WriteLine(message);
            powerAction();
            failure = ResultErr.CreateFailure(ResultCode.Failure,
                "cause='PowerActionReturned' message='Cosmos konnte die Energieaktion nicht abschliessen.'");
        }
        catch (Exception exception) { failure = ResultErr.CreateFromException(exception); }
        if (restore == null) return failure;
        ResultErr restored;
        try { restored = restore(); }
        catch (Exception exception) { restored = ResultErr.CreateFromException(exception); }
        return restored.IsOK() ? failure : ResultErr.CreateFailure(failure.Code, failure.Message + " " + restored.Message);
    }
}
