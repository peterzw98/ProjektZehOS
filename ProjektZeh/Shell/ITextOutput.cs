namespace ProjektZeh.Shell;

/// <summary>
/// Ausgabeziel fuer Konsole und spaetere Terminalfenster.
/// </summary>
internal interface ITextOutput
{
    void WriteLine(string text);
    void Clear();
}

/// <summary>Nimmt Inhalt ohne angehaengten Zeilenumbruch an (Pipe und Umleitung); Ausgaben ohne dies bekommen Zeilen.</summary>
internal interface IRawTextOutput : ITextOutput
{
    void WriteRaw(string text);
}

/// <summary>Ersetzt die zuletzt geschriebene Fortschrittszeile, solange keine normale Ausgabe dazwischenliegt.</summary>
internal interface IProgressOutput : ITextOutput
{
    void WriteProgress(string text);
}
