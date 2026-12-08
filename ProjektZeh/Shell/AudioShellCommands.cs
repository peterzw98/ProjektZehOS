using System;
using System.Globalization;
using ProjektZeh.Audio;
using ProjektZeh.Shared;

namespace ProjektZeh.Shell;

/// <summary>Befehl <c>audio</c> (AUD-4): zeigt Gerät, Lautstärke, Stumm und Ströme, ändert Lautstärke/Stumm und spielt den Testton. Nur der laufende Wert; gespeichert wird in den Einstellungen.</summary>
internal sealed class AudioShellCommands(AudioService audio, Action<string> log)
{
    private const string Usage = "audio [status | volume <0-100> | mute on|off | test]";

    public ShellCommand[] Commands { get; } =
    [
        new("audio", Usage, "Zeigt den Audiostatus (Gerät, Lautstärke, Stumm, Ströme); volume setzt die Lautstärke, mute schaltet stumm, test spielt einen Testton.", true,
            (arguments, output) => Execute(audio, log, arguments, output))
    ];

    private static ResultErr Execute(AudioService audio, Action<string> log, string[] arguments, ITextOutput output)
    {
        string verb = arguments.Length == 0 ? "status" : arguments[0].ToLowerInvariant();
        switch (verb)
        {
            case "status" when arguments.Length <= 1:
                return Status(audio, output);
            case "test" when arguments.Length == 1:
                var played = audio.PlayTestTone();
                if (played.IsOK())
                {
                    output.WriteLine("Testton gespielt.");
                    log("Testton gespielt."); // serieller Beleg fuer test-audio-guest.py
                }
                return played;
            case "volume" when arguments.Length == 2
                && int.TryParse(arguments[1], NumberStyles.None, CultureInfo.InvariantCulture, out int volume) && volume <= 100:
                audio.Apply(volume, audio.Mixer.Muted);
                return Status(audio, output, "Lautstärke");
            case "mute" when arguments.Length == 2 && arguments[1].ToLowerInvariant() is "on" or "off":
                audio.Apply(audio.Mixer.MasterVolume, string.Equals(arguments[1], "on", StringComparison.OrdinalIgnoreCase));
                return Status(audio, output, "Stumm");
            default:
                return ResultErr.CreateFailure(ResultCode.InvalidArgument, $"cause='InvalidArguments' message='Verwendung: {Usage}'");
        }
    }

    // only: nur diese Zeile (nach einer Änderung); sonst alle vier.
    private static ResultErr Status(AudioService audio, ITextOutput output, string? only = null)
    {
        var mixer = audio.Mixer;
        var lines = new (string Name, string Text)[]
        {
            ("Gerät", audio.DeviceName), ("Lautstärke", mixer.MasterVolume.ToString(CultureInfo.InvariantCulture)),
            ("Stumm", mixer.Muted ? "ja" : "nein"), ("Ströme", mixer.CopyStreams([]).ToString(CultureInfo.InvariantCulture))
        };
        foreach (var (name, text) in lines)
            if (only is null || only == name) output.WriteLine($"{name}: {text}");
        return ResultErr.CreateSuccess();
    }
}
