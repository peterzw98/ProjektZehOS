using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using ProjektZeh.Audio;
using ProjektZeh.Shared;
using ProjektZeh.Shell;

namespace ProjektZeh.Tests;

[TestClass]
public sealed class AudioShellCommandsTests
{
    private readonly List<string> lines = [];
    private readonly Mock<ITextOutput> output = new();

    public AudioShellCommandsTests() =>
        output.Setup(target => target.WriteLine(It.IsAny<string>())).Callback<string>(lines.Add);

    private static (ShellService Shell, AudioService Audio) Create(string? device = "hda", bool start = true)
    {
        var mock = new Mock<IAudioOutputDevice>();
        mock.SetupGet(target => target.DeviceName).Returns(device);
        mock.Setup(target => target.Start(It.IsAny<AudioMixer>())).Returns(true);
        mock.SetupGet(target => target.IsPlaying).Returns(true);
        var audio = new AudioService(new AudioMixer(), mock.Object);
        if (start) audio.Start();
        return (new ShellService(new AudioShellCommands(audio, _ => { }).Commands), audio);
    }

    [DataTestMethod]
    [DataRow("audio")]
    [DataRow("audio status")]
    public void Status_ShowsDeviceVolumeMuteStreams(string input)
    {
        var (shell, _) = Create();

        Assert.IsTrue(shell.ExecuteLine(input, output.Object).IsOK());

        CollectionAssert.AreEqual(new[] { "Gerät: hda", "Lautstärke: 80", "Stumm: nein", "Ströme: 0" }, lines);
    }

    [TestMethod]
    public void Status_WithoutDevice_ShowsNoDevice()
    {
        var (shell, _) = Create(device: null, start: false);

        shell.ExecuteLine("audio", output.Object);

        Assert.AreEqual("Gerät: Kein Audiogerät", lines[0]);
    }

    [TestMethod]
    public void Volume_SetsAndReports()
    {
        var (shell, audio) = Create();

        Assert.IsTrue(shell.ExecuteLine("audio volume 35", output.Object).IsOK());

        CollectionAssert.AreEqual(new[] { "Lautstärke: 35" }, lines);
        Assert.AreEqual(35, audio.Mixer.MasterVolume);
    }

    [DataTestMethod]
    [DataRow("audio volume 101")]
    [DataRow("audio volume x")]
    [DataRow("audio volume -1")]
    [DataRow("audio volume")]
    public void Volume_Invalid_ReportsUsageAndKeepsValue(string input)
    {
        var (shell, audio) = Create();

        var result = shell.ExecuteLine(input, output.Object);

        Assert.AreEqual(ResultCode.InvalidArgument, result.Code);
        StringAssert.Contains(result.Message, "Verwendung: audio");
        Assert.AreEqual(80, audio.Mixer.MasterVolume);
    }

    [TestMethod]
    public void Mute_OnOff_SetsAndReports()
    {
        var (shell, audio) = Create();

        shell.ExecuteLine("audio mute on", output.Object);
        Assert.IsTrue(audio.Mixer.Muted);
        shell.ExecuteLine("audio mute off", output.Object);
        Assert.IsFalse(audio.Mixer.Muted);

        CollectionAssert.AreEqual(new[] { "Stumm: ja", "Stumm: nein" }, lines);
        Assert.AreEqual(ResultCode.InvalidArgument, shell.ExecuteLine("audio mute maybe", output.Object).Code);
    }

    [TestMethod]
    public void Test_PlaysToneAndReports()
    {
        var (shell, audio) = Create();

        Assert.IsTrue(shell.ExecuteLine("audio test", output.Object).IsOK());

        CollectionAssert.AreEqual(new[] { "Testton gespielt." }, lines);
        Assert.IsTrue(audio.Mixer.CopyStreams([]) == 1);
    }

    [TestMethod]
    public void Test_WithoutDevice_ReturnsServiceError()
    {
        var (shell, _) = Create(device: null, start: false);

        var result = shell.ExecuteLine("audio test", output.Object);

        Assert.AreEqual(ResultCode.Failure, result.Code);
        StringAssert.Contains(result.Message, "Kein Audiogerät");
        Assert.AreEqual(0, lines.Count);
    }

    [TestMethod]
    public void Help_ListsAudio()
    {
        var (shell, _) = Create();

        shell.ExecuteLine("help", output.Object);

        Assert.AreEqual(1, lines.FindAll(line => line.StartsWith("audio", System.StringComparison.Ordinal)).Count);
    }
}
