using System;
using System.Threading;
using ProjektZeh.Scheduling;
using ProjektZeh.Shared;

namespace ProjektZeh.Network;

internal sealed class NetworkAutoConfiguration(INetworkService network, BackgroundTaskService tasks, Action<string> log,
    Func<NetworkSettings>? settings = null)
{
    public const int RetryMilliseconds = 10000;
    /// <summary>Standard-Zeitserver (freigegeben von Peter, 17.11.2026).</summary>
    public const string TimeServer = "pool.ntp.org";
    private const int TimeAttempts = 3;
    // Gespeicherte Wahl der Seite „Netzwerk“ (Bedienbarkeit S3), verzoegert und bei jedem Versuch neu gelesen, weil die Automatik
    // vor den Konten entsteht und /data erst danach eingebunden wird.
    private readonly object gate = new();
    private bool enabled;
    private bool running;
    private int taskId;
    private string? failure;

    public ResultErr Start()
    {
        lock (gate) { enabled = true; return running ? ResultErr.CreateSuccess() : StartWorker(); }
    }

    public void Stop()
    {
        lock (gate) { enabled = false; if (running) tasks.Cancel(taskId); }
    }

    private ResultErr StartWorker()
    {
        running = true;
        var started = tasks.Start("net auto", Work, OnFinished);
        if (!started.IsOK()) { running = false; return started.Status; }
        taskId = started.Value;
        return ResultErr.CreateSuccess();
    }

    private void Work(BackgroundTaskContext context)
    {
        string? error = null;
        try { Run(network, context, log, settings: settings); }
        catch (OperationCanceledException) { }
        catch (Exception exception) { error = exception.Message; }
        lock (gate) failure = error;
    }

    // Erst nach dem Ende des alten Jobs: sonst zaehlt er beim Neustart noch gegen die Aufgabengrenze (#244).
    private void OnFinished()
    {
        string? error;
        ResultErr restarted = ResultErr.CreateSuccess();
        lock (gate)
        {
            running = false;
            error = failure;
            failure = null;
            // Ein fehlgeschlagener Shutdown kann Start anfordern, waehrend Cosmos noch im alten DHCP-Aufruf wartet.
            if (enabled && error == null) restarted = StartWorker();
        }
        if (error != null) log("Netzwerkautomatik fehlgeschlagen: " + error);
        if (!restarted.IsOK()) log("Netzwerkautomatik nicht gestartet: " + restarted.Message);
    }

    /// <param name="settings">Gespeicherte Wahl; null oder eine Ausnahme beim Lesen = DHCP mit dem Standard-Zeitserver.</param>
    public static void Run(INetworkService network, BackgroundTaskContext context, Action<string> log,
        int retryMilliseconds = RetryMilliseconds, Func<NetworkSettings>? settings = null)
    {
        string? previous = null;
        int timeAttempts = 0;
        while (!context.Token.IsCancellationRequested)
        {
            var chosen = Read(settings);
            var status = network.Status;
            if (status.Adapter && status.Link && status.Address == null)
            {
                // Der Dienst prueft nach dem Warten auf die Sperre erneut, damit net static/net dhcp Vorrang behalten.
                var result = chosen.Dhcp ? network.Execute("auto-dhcp", [], context.Token)
                    : network.Execute("auto-static", chosen.StaticArguments, context.Token);
                if (context.Token.IsCancellationRequested) return;
                string text = result.IsOK() ? result.Value ?? "IPv4 konfiguriert." : result.Status.Message;
                if (!string.Equals(previous, text, StringComparison.Ordinal)) { log(text); previous = text; }
                status = network.Status;
            }
            // Etappe 12.2: nach der ersten Adresse einmal die Uhr abgleichen, bei Fehlern hoechstens dreimal je Lauf.
            if (status.Address != null && timeAttempts < TimeAttempts && !ProjektZeh.SystemServices.SystemClock.IsSynchronized)
            {
                timeAttempts++;
                var time = network.Execute("time", [chosen.TimeServer], context.Token);
                if (context.Token.IsCancellationRequested) return;
                log(time.IsOK() ? time.Value ?? "Uhr abgeglichen." : "Zeitabgleich fehlgeschlagen: " + time.Status.Message);
            }
            if (!context.Sleep(retryMilliseconds)) return;
        }
    }

    private static NetworkSettings Read(Func<NetworkSettings>? settings)
    {
        try { return settings?.Invoke() ?? Default; }
        catch (Exception) { return Default; }
    }

    private static readonly NetworkSettings Default = new();
}
