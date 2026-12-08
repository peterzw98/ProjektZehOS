using System;
using System.Buffers.Binary;
using ProjektZeh.Shared;

namespace ProjektZeh.Audio;

/// <summary>Grenze zur Hardware (AUD-2). Im Kernel <c>CosmosAudioOutput</c>, im Test ein Mock.</summary>
internal interface IAudioOutputDevice
{
    /// <summary>Name des Ausgabegeräts; null ohne Gerät.</summary>
    string? DeviceName { get; }

    /// <summary>Startet die endlose Wiedergabe des Mischers. False, wenn das Gerät das Format ablehnt oder nicht startet.</summary>
    bool Start(AudioMixer mixer);
}

/// <summary>
/// Audiodienst für Oberfläche und Shell: hält den Mischer, startet einmal beim Boot die Ausgabe und spielt den Testton.
/// Start läuft einmal im Kernelthread; Apply und PlayTestTone dürfen aus beliebigen Threads kommen (der Mischer sperrt selbst).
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
    private readonly object toneSync = new();
    private AudioMixerStream? toneStream;
    private volatile bool available;
    private string deviceName = NoDeviceName;

    public AudioMixer Mixer => mixer;

    /// <summary>Wahr nach einem erfolgreichen <see cref="Start"/>.</summary>
    public bool IsAvailable => available;

    /// <summary>Name des laufenden Geräts oder <see cref="NoDeviceName"/>.</summary>
    public string DeviceName => available ? deviceName : NoDeviceName;

    /// <summary>Einmal beim Boot. Ohne Gerät oder bei abgelehntem Format ein Fehler mit Ursache; wirft nicht.</summary>
    public ResultErr Start()
    {
        if (available)
            return ResultErr.CreateSuccess();
        try
        {
            string? name = output.DeviceName;
            if (name is null)
                return ResultErr.CreateFailure(ResultCode.NotFound, NoDeviceName);
            if (!output.Start(mixer))
                return ResultErr.CreateFailure(ResultCode.Failure, $"Audiogerät {name} startet nicht mit 48 kHz Stereo 16 Bit.");
            deviceName = name;
            available = true;
            return ResultErr.CreateSuccess();
        }
        catch (Exception exception)
        {
            return ResultErr.CreateFromException(exception);
        }
    }

    /// <summary>440 Hz, eine Sekunde, Amplitude 8000 über einen eigenen Strom (Besitzer 0, „System“). Ein neuer Aufruf beginnt den Ton von vorn.</summary>
    public ResultErr PlayTestTone()
    {
        if (!available)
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
