using System;
using System.Buffers.Binary;
using ProjektZeh.Shared;

namespace ProjektZeh.Audio;

/// <summary>Grenze zur Hardware (AUD-2). Im Kernel <c>CosmosAudioOutput</c>, im Test ein Mock.</summary>
internal interface IAudioOutputDevice
{
    /// <summary>Name des Ausgabegeräts; null ohne Gerät.</summary>
    string? DeviceName { get; }

    /// <summary>
    /// Startet die endlose Wiedergabe des Mischers; läuft sie schon, true ohne zweiten Start. False, wenn das Gerät das Format
    /// ablehnt oder nicht startet (auch solange eine beendete Wiedergabe das Gerät noch hält).
    /// </summary>
    bool Start(AudioMixer mixer);

    /// <summary>Wahr, solange die Wiedergabe das Gerät speist. Cosmos beendet sie, wenn das Gerät eine Sekunde nichts abnimmt.</summary>
    bool IsPlaying { get; }

    /// <summary>Beendet die Wiedergabe und wartet kurz, bis das Gerät angehalten ist. False, wenn sie danach noch läuft.</summary>
    bool Stop();
}

/// <summary>
/// Audiodienst für Oberfläche und Shell: hält den Mischer, startet beim Boot die Ausgabe, hält sie am Laufen und spielt den Testton.
/// Start, KeepPlaying, Suspend und Resume sperren <c>stateSync</c> (aus Kernel-, Wächter- und Shellthread); Apply und PlayTestTone
/// dürfen aus beliebigen Threads kommen (der Mischer sperrt selbst).
/// </summary>
internal sealed class AudioService(AudioMixer mixer, IAudioOutputDevice output)
{
    public const string NoDeviceName = "Kein Audiogerät";
    public const int TestToneFrequency = 440, TestToneAmplitude = 8000, TestToneOwnerId = 0;
    public const string TestToneOwnerName = "System";

    // Testton als Mono 48 kHz: eine Sekunde sind 96000 Byte und passen ganz in den Ring (131072 Byte); Stereo (192000 Byte) nicht.
    private const int TestToneRate = AudioMixer.OutputRate;
    private const int ChunkSamples = 2048;

    private readonly AudioMixer mixer = mixer ?? throw new ArgumentNullException(nameof(mixer));
    private readonly IAudioOutputDevice output = output ?? throw new ArgumentNullException(nameof(output));
    // Sperrreihenfolge: toneSync vor dem lock des Mischers (PlayTestTone schreibt unter toneSync in den Mischer). stateSync steht
    // allein: darin keine Mischer- oder Tonsperre; die Wiedergabe liest den Mischer in ihrem eigenen Thread.
    private readonly object toneSync = new();
    private readonly object stateSync = new();
    private AudioMixerStream? toneStream;
    // wanted: die Ausgabe soll laufen (nach erfolgreichem Start, bis Suspend). suspended: Suspend hat sie für eine Energieaktion
    // angehalten. outageReported: das aktuelle Ende ist schon protokolliert.
    private volatile bool wanted;
    private bool suspended, outageReported;
    private string deviceName = NoDeviceName;

    public AudioMixer Mixer => mixer;

    /// <summary>Wahr, solange die gestartete Ausgabe wirklich läuft; nach einem Ende der Wiedergabe falsch bis zum Neustart.</summary>
    public bool IsAvailable => wanted && output.IsPlaying;

    /// <summary>Name des laufenden Geräts oder <see cref="NoDeviceName"/>.</summary>
    public string DeviceName => IsAvailable ? deviceName : NoDeviceName;

    /// <summary>Beim Boot. Ohne Gerät oder bei abgelehntem Format ein Fehler mit Ursache; wirft nicht.</summary>
    public ResultErr Start()
    {
        lock (stateSync)
        {
            if (wanted && output.IsPlaying)
                return ResultErr.CreateSuccess();
            try
            {
                string? name = output.DeviceName;
                if (name is null)
                    return ResultErr.CreateFailure(ResultCode.NotFound, NoDeviceName);
                if (!output.Start(mixer))
                    return ResultErr.CreateFailure(ResultCode.Failure, $"Audiogerät {name} startet nicht mit 48 kHz Stereo 16 Bit.");
                deviceName = name;
                wanted = true;
                outageReported = false;
                return ResultErr.CreateSuccess();
            }
            catch (Exception exception)
            {
                return ResultErr.CreateFromException(exception);
            }
        }
    }

    /// <summary>
    /// Wächter (etwa jede Sekunde): Ist die gewollte Wiedergabe beendet (Cosmos gibt auf, wenn das Gerät eine Sekunde nichts
    /// abnimmt), startet er sie neu; sonst hinge /dev/dsp mit vollem Ring für immer. Liefert die Protokollzeile, aber nur einmal
    /// je Ende; ein scheiternder Neustart wird bei jedem Aufruf still wiederholt. Wirft nicht.
    /// </summary>
    public string? KeepPlaying()
    {
        lock (stateSync)
        {
            if (!wanted || output.IsPlaying)
                return null;
            bool restarted;
            try { restarted = output.Start(mixer); }
            catch (Exception) { restarted = false; }
            if (outageReported)
            {
                if (restarted) outageReported = false;
                return null;
            }
            outageReported = !restarted;
            // Ohne Umlaute: das serielle Protokoll kommt als Latin-1 an.
            return restarted
                ? $"Wiedergabe auf {deviceName} beendet, neu gestartet."
                : $"Wiedergabe auf {deviceName} beendet, Neustart gescheitert; neuer Versuch je Sekunde.";
        }
    }

    /// <summary>Vor shutdown/reboot: hält eine laufende Ausgabe an, damit das Gerät den Ring nicht weiterspielt. Wirft nicht.</summary>
    public void Suspend()
    {
        lock (stateSync)
        {
            if (!wanted)
                return;
            wanted = false;
            suspended = true;
            try { output.Stop(); }
            catch (Exception) { }
        }
    }

    /// <summary>Nach abgebrochener Energieaktion: startet eine von <see cref="Suspend"/> angehaltene Ausgabe wieder. Scheitert der
    /// Start, holt ihn <see cref="KeepPlaying"/> nach. Ohne vorheriges Suspend (Recovery, kein Gerät) geschieht nichts.</summary>
    public void Resume()
    {
        lock (stateSync)
        {
            if (!suspended)
                return;
            suspended = false;
            wanted = true;
            outageReported = false;
            try { output.Start(mixer); }
            catch (Exception) { }
        }
    }

    /// <summary>440 Hz, eine Sekunde, Amplitude 8000 über einen eigenen Strom (Besitzer 0, „System“). Ein neuer Aufruf beginnt den Ton von vorn.</summary>
    public ResultErr PlayTestTone()
    {
        if (!IsAvailable)
            return ResultErr.CreateFailure(ResultCode.Failure, NoDeviceName);

        lock (toneSync)
        {
            // Der Strom bleibt offen und wird wiederverwendet, damit Testtöne keinen Platz im Mischer verbrauchen.
            toneStream ??= mixer.Open(TestToneOwnerId, TestToneOwnerName);
            if (toneStream is null)
                return ResultErr.CreateFailure(ResultCode.Failure, "Mischer voll: kein Strom für den Testton frei.");

            toneStream.Drop();
            if (!toneStream.TrySetFormat(1, TestToneRate))
                return ResultErr.CreateFailure(ResultCode.Failure, "Testton: Format 48 kHz Mono abgelehnt.");

            Span<byte> chunk = stackalloc byte[ChunkSamples * 2];
            for (int first = 0; first < TestToneRate; first += ChunkSamples)
            {
                int samples = Math.Min(ChunkSamples, TestToneRate - first);
                for (int i = 0; i < samples; i++)
                    BinaryPrimitives.WriteInt16LittleEndian(chunk[(i * 2)..], ToneSample(first + i));
                int bytes = samples * 2;
                if (toneStream.Write(chunk[..bytes]) != bytes)
                    return ResultErr.CreateFailure(ResultCode.Failure, "Testton passt nicht in den Ring.");
            }
        }

        return ResultErr.CreateSuccess();
    }

    /// <summary>Setzt Gesamtlautstärke (0..100, geklemmt) und Stumm.</summary>
    public void Apply(int volume, bool muted)
    {
        mixer.MasterVolume = volume;
        mixer.Muted = muted;
    }

    private static short ToneSample(int index) =>
        (short)Math.Round(TestToneAmplitude * Math.Sin(2 * Math.PI * TestToneFrequency * index / TestToneRate));
}
