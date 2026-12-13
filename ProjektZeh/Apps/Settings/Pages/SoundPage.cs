using System;
using System.Collections.Generic;
using System.Globalization;
using ProjektZeh.Audio;
using ProjektZeh.Graphics;
using ProjektZeh.Input;
using ProjektZeh.Shared;
using ProjektZeh.UI;

namespace ProjektZeh.Apps.Settings;

/// <summary>Seite „Ton“ (AUD-6): Gesamtlautstaerke, Stumm, Testton und Lautstaerke je Programm.</summary>
internal sealed class SoundPage : SettingsPage
{
    private const int MaximumOwnerRows = 6;
    private readonly DesktopPreferences preferences;
    private readonly AudioService? audio;
    internal readonly UiSlider volume = new();
    internal readonly UiButton mute;
    internal readonly UiButton testTone;
    internal readonly UiSlider[] ownerVolumes = new UiSlider[MaximumOwnerRows];
    private readonly int[] ownerIds = new int[MaximumOwnerRows];
    private readonly string[] ownerNames = new string[MaximumOwnerRows];
    private readonly AudioStreamInfo[] streamInfos = new AudioStreamInfo[AudioMixer.MaxStreams];
    private readonly UiControl[] controls;
    private int ownerCount;
    private bool syncingSound, soundDirty, soundError, gestureRunning;
    private string soundStatus = "";
    private int labelWidth;

    public SoundPage(DesktopPreferences preferences, AudioService? audio)
    {
        this.preferences = preferences;
        this.audio = audio;
        volume.Changed = _ => SoundChanged();
        mute = new("Stumm", ToggleMute);
        testTone = new("Testton", PlayTestTone);
        for (int index = 0; index < ownerVolumes.Length; index++)
        {
            int row = index;
            ownerVolumes[index] = new UiSlider { Changed = value => { if (!syncingSound && row < ownerCount) audio?.Mixer.SetOwnerVolume(ownerIds[row], value); } };
        }
        controls = [volume, mute, testTone, .. ownerVolumes];
    }

    public override string Id => "ton";
    public override string Title => "Ton";
    public override IReadOnlyList<UiControl> Controls => controls;
    public override string Status => soundStatus.Length > 0 ? soundStatus : preferences.Status;
    public override bool StatusIsError => soundStatus.Length > 0 ? soundError : preferences.StatusIsError;

    private bool HasDevice => audio?.IsAvailable == true;

    public override bool Handle(InputEvent value)
    {
        // Beim Ziehen wirkt der Wert sofort am Mischer; gespeichert wird erst nach Loslassen oder Tastendruck (eine Schreibung je Geste).
        // Das Ereignis selbst bearbeitet danach das Panel; Refresh speichert, sobald eine Geste endet.
        gestureRunning = value.Type is InputEventType.PointerMove or InputEventType.PointerDown;
        return false;
    }

    private void ToggleMute()
    {
        mute.Selected = !mute.Selected;
        SoundChanged();
    }

    private void SoundChanged()
    {
        if (syncingSound || audio == null) return;
        audio.Apply(volume.Value, mute.Selected);
        soundDirty = true;
    }

    private void SaveSound()
    {
        soundDirty = false;
        // Ein Fehler steht danach in preferences.Status.
        preferences.ApplyDeferred(preferences.Settings with { Volume = volume.Value, Muted = mute.Selected });
        soundError = false;
        soundStatus = "";
    }

    private void PlayTestTone()
    {
        var result = audio?.PlayTestTone() ?? ResultErr.CreateFailure(ResultCode.NotFound, "Kein Audiogeraet gefunden");
        soundError = !result.IsOK();
        soundStatus = soundError ? "Testton fehlgeschlagen: " + result.Message : "Testton gespielt.";
    }

    // Regler spiegeln den gespeicherten Wert und die Mischerlautstaerke der Programme; syncingSound verhindert Rueckschreiben.
    public override void Refresh(bool active)
    {
        if (soundDirty && (!active || !gestureRunning)) SaveSound();
        syncingSound = true;
        if (!soundDirty)
        {
            volume.Value = preferences.Settings.Volume;
            mute.Selected = preferences.Settings.Muted;
        }
        ownerCount = 0;
        if (audio != null)
        {
            int total = Math.Min(audio.Mixer.CopyStreams(streamInfos), streamInfos.Length);
            for (int index = 0; index < total && ownerCount < MaximumOwnerRows; index++)
            {
                var info = streamInfos[index];
                // Der Testton-Strom bleibt offen und gehoert nicht in die Programmliste; ein Besitzer erscheint einmal.
                if (info.OwnerId == AudioService.TestToneOwnerId || Array.IndexOf(ownerIds, info.OwnerId, 0, ownerCount) >= 0) continue;
                ownerIds[ownerCount] = info.OwnerId;
                ownerNames[ownerCount] = info.OwnerName;
                ownerVolumes[ownerCount].Value = info.Volume;
                ownerCount++;
            }
        }
        syncingSound = false;
        volume.Enabled = mute.Enabled = testTone.Enabled = active && HasDevice;
        for (int index = 0; index < ownerVolumes.Length; index++) ownerVolumes[index].Enabled = active && HasDevice && index < ownerCount;
    }

    // Kompakt wie die Anmeldeseite: eine Zeile je Regler, damit bei 1024x720 mit 16x32-Schrift alles ueber der Statuszeile bleibt.
    public override void Layout(UiRect area, UiPainter painter)
    {
        int left = area.X, inner = area.Width;
        int row = painter.GlyphHeight + 8, gap = 4, glyph = painter.GlyphWidth;
        labelWidth = 12 * glyph;
        int sliderX = left + labelWidth, sliderWidth = Math.Max(48, inner - labelWidth - 4 * glyph - 8);
        int volumeTop = area.Y + row + gap;
        volume.Bounds = new(sliderX, volumeTop, sliderWidth, row);
        int buttonTop = volumeTop + row + gap;
        mute.Bounds = new(left, buttonTop, 5 * glyph + 24, row);
        testTone.Bounds = new(left + mute.Bounds.Width + 12, buttonTop, 7 * glyph + 24, row);
        int ownerTop = buttonTop + row + gap + painter.GlyphHeight + 4;
        for (int index = 0; index < ownerVolumes.Length; index++) ownerVolumes[index].Bounds = new(sliderX, ownerTop + index * (row + gap), sliderWidth, row);
    }

    internal IEnumerable<UiRect> ControlBounds()
    {
        yield return volume.Bounds; yield return mute.Bounds; yield return testTone.Bounds;
        for (int index = 0; index < Math.Max(1, ownerCount); index++) yield return ownerVolumes[index].Bounds;
    }

    public override void Draw(PixelSurface surface, UiPainter painter, int x, int y, UiRect area, bool active)
    {
        int left = x + area.X, inner = area.Width;
        int glyph = painter.GlyphWidth;
        painter.Text(surface, HasDevice ? "Ausgabegerät: " + audio!.DeviceName : "Kein Audiogerät gefunden", left, y + area.Y, inner,
            HasDevice ? UiPainter.Foreground : UiPainter.Warning);
        int textY = (painter.GlyphHeight + 8 - painter.GlyphHeight) / 2;
        var tint = HasDevice ? UiPainter.Foreground : UiPainter.Secondary;
        painter.Text(surface, "Lautstärke", left, y + volume.Bounds.Y + textY, labelWidth, tint);
        volume.Draw(surface, painter, x, y, active);
        painter.Text(surface, volume.Value.ToString(CultureInfo.InvariantCulture), volume.Bounds.X + volume.Bounds.Width + 8 + x, y + volume.Bounds.Y + textY, 4 * glyph, tint);
        mute.Draw(surface, painter, x, y, active);
        testTone.Draw(surface, painter, x, y, active);
        painter.Text(surface, "Programme", left, y + testTone.Bounds.Y + testTone.Bounds.Height + 4, inner, UiPainter.Secondary);
        if (ownerCount == 0)
        {
            painter.Text(surface, "Kein Programm spielt gerade Ton.", left, y + ownerVolumes[0].Bounds.Y + textY, inner, UiPainter.Secondary);
            return;
        }
        for (int index = 0; index < ownerCount; index++)
        {
            var bounds = ownerVolumes[index].Bounds;
            painter.Text(surface, ownerNames[index], left + glyph, y + bounds.Y + textY, labelWidth - glyph, tint);
            ownerVolumes[index].Draw(surface, painter, x, y, active);
            painter.Text(surface, ownerVolumes[index].Value.ToString(CultureInfo.InvariantCulture), x + bounds.X + bounds.Width + 8, y + bounds.Y + textY, 4 * glyph, tint);
        }
    }
}
