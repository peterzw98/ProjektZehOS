using System;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace ProjektZeh.Packages;

/// <summary>
/// Begrenzte Wiederholung eines Dateiabrufs bei Verbindungs- und Zeitlimitfehlern (#1151). Jeder Versuch oeffnet einen neuen
/// Socket mit dem naechsten lokalen Quellport. Pruefsummen-, Signatur- und Groessenfehler sowie fehlende Dateien werden nie
/// wiederholt; die Pruefung selbst liegt weiter in PackageStore.
/// </summary>
internal static class NetworkRetry
{
    internal const int Attempts = 3;

    internal static T Run<T>(Func<T> attempt, CancellationToken token, int pauseMilliseconds = 500)
    {
        for (int number = 1; ; number++)
        {
            try { return attempt(); }
            catch (Exception exception) when (number < Attempts && IsTransient(exception))
            {
                token.ThrowIfCancellationRequested();
                if (pauseMilliseconds > 0) token.WaitHandle.WaitOne(pauseMilliseconds * number);
            }
        }
    }

    /// <summary>Macht einen Fehler nach geschriebenen Bytes endgueltig (EndOfStream wird nie wiederholt), Meldung bleibt erhalten.</summary>
    internal static T NoRetryAfterWrite<T>(Func<T> body, Func<bool> wrote)
    {
        try { return body(); }
        catch (Exception exception) when (wrote() && exception is not OperationCanceledException)
        { throw new EndOfStreamException(exception.Message, exception); }
    }

    // FileNotFound (404) und EndOfStream (Abbruch nach Beginn des Schreibens) sind IOExceptions, aber kein Verbindungsfehler.
    private static bool IsTransient(Exception exception) =>
        exception is SocketException || exception is IOException and not (FileNotFoundException or EndOfStreamException or DirectoryNotFoundException);
}
