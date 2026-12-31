using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using WinKit.App;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using WinKit.Output;

namespace WinKit.Tests;

internal static partial class UnitTests
{
    private static TtsDomain.VoiceInfo[] TestVoices() => [
        new("voice-a", "Microsoft Zira", "409", true),
        new("voice-b", "Microsoft Huihui", "804", false),
        new("voice-c", "Microsoft Huihui", "804", false),
    ];

    private static void TtsVoiceSelectionAndValidation()
    {
        var voices = TestVoices();
        Assert.Equal(0, TtsDomain.SelectVoice(voices, null));
        Assert.Equal(0, TtsDomain.SelectVoice(voices, "zira"));
        Assert.Equal(1, TtsDomain.SelectVoice(voices, "VOICE-B"));
        Assert.Equal(2, Assert.Throws<WinException>(() => TtsDomain.SelectVoice(voices, "Huihui")).Error.ExitCode);
        Assert.Equal(4, Assert.Throws<WinException>(() => TtsDomain.SelectVoice(voices, "unknown")).Error.ExitCode);
        Assert.Equal(5, Assert.Throws<WinException>(() => TtsDomain.SelectVoice([], null)).Error.ExitCode);
        Assert.Equal(5, Assert.Throws<WinException>(() => TtsDomain.SelectVoice([voices[1]], null)).Error.ExitCode);
        TtsDomain.Validate("hello", null, -10, 0);
        TtsDomain.Validate("hello", null, 10, 100);
        Assert.Throws<WinException>(() => TtsDomain.Validate(" ", null, 0, 100));
        Assert.Throws<WinException>(() => TtsDomain.Validate("hello", "", 0, 100));
        Assert.Throws<WinException>(() => TtsDomain.Validate("hello", null, -11, 100));
        Assert.Throws<WinException>(() => TtsDomain.Validate("hello", null, 0, 101));
        Assert.Throws<WinException>(() => TtsDomain.Validate("a\0b", null, 0, 100));
        Assert.Throws<WinException>(() => TtsDomain.Validate(new string('a', 50001), null, 0, 100));
    }

    private static void TtsDryRunDoesNotSpeak()
    {
        var voices = TestVoices();
        int calls = 0;
        void FakeSpeak(int i, string text, int rate, int volume)
        {
            calls++;
            Assert.Equal(1, i);
            Assert.Equal("<speak>你好</speak>", text);
            Assert.Equal(-2, rate);
            Assert.Equal(35, volume);
        }
        var preview = TtsDomain.ExecuteSpeech("<speak>你好</speak>", "voice-b", -2, 35, true, voices, FakeSpeak);
        Assert.Equal(0, calls);
        Assert.True(preview["dry_run"]!.GetValue<bool>());
        Assert.Equal("voice-b", preview["intended"]!["voice"]!["id"]!.GetValue<string>());
        Assert.False(preview.ToJsonString().Contains("<speak>", StringComparison.Ordinal));
        var actual = TtsDomain.ExecuteSpeech("<speak>你好</speak>", "voice-b", -2, 35, false, voices, FakeSpeak);
        Assert.Equal(1, calls);
        Assert.True(actual["spoken"]!.GetValue<bool>());
        Assert.False(actual.ToJsonString().Contains("<speak>", StringComparison.Ordinal));
    }

    private static void MimoDryRunAndPayload()
    {
        Assert.Equal("mimo_default", MimoTtsDomain.ResolveVoice(null));
        Assert.Equal("Chloe", MimoTtsDomain.ResolveVoice("chloe"));
        Assert.Throws<WinException>(() => MimoTtsDomain.ResolveVoice("invalid"));
        int calls = 0;
        byte[] FakeSynth(string text, string voice, string style) { calls++; throw new AssertionException("dry-run called provider"); }
        void FakePlay(byte[] wave) { calls++; throw new AssertionException("dry-run played audio"); }
        var preview = MimoTtsDomain.Execute("private test", "茉莉", "自然", -2, 42, true, FakeSynth, FakePlay);
        Assert.Equal(0, calls);
        Assert.True(preview["dry_run"]!.GetValue<bool>());
        Assert.Equal("茉莉", preview["intended"]!["voice"]!.GetValue<string>());
        Assert.False(preview.ToJsonString().Contains("private test", StringComparison.Ordinal));
        var body = MimoTtsDomain.Payload("sample", "茉莉", "natural");
        Assert.Equal("mimo-v2.5-tts", body["model"]!.GetValue<string>());
        Assert.Equal("sample", body["messages"]![1]!["content"]!.GetValue<string>());
        Assert.Equal("wav", body["audio"]!["format"]!.GetValue<string>());
        using var invalid = System.Text.Json.JsonDocument.Parse("{}");
        Assert.Throws<WinException>(() => MimoTtsDomain.DecodeAudio(invalid.RootElement));
        Assert.Throws<WinException>(() => MimoTtsDomain.Execute(new string('a', 3001), null, null, 0, 100, true, FakeSynth, FakePlay));
        Assert.Throws<WinException>(() => MimoTtsDomain.Execute("test", null, " ", 0, 100, true, FakeSynth, FakePlay));
        Assert.Equal(0, calls);
    }

    private static void MimoWaveValidationAndVolume()
    {
        // Two mono PCM16 samples, no actual playback.
        byte[] wav = [
            82,73,70,70,40,0,0,0,87,65,86,69,
            102,109,116,32,16,0,0,0,1,0,1,0,192,93,0,0,128,187,0,0,2,0,16,0,
            100,97,116,97,4,0,0,0,232,3,24,252
        ];
        var encoded = new JsonObject { ["choices"] = new JsonArray(new JsonObject {
            ["message"] = new JsonObject { ["audio"] = new JsonObject { ["data"] = Convert.ToBase64String(wav) } }
        }) };
        using var json = System.Text.Json.JsonDocument.Parse(encoded.ToJsonString());
        byte[] decoded = MimoTtsDomain.DecodeAudio(json.RootElement);
        Assert.True(decoded.SequenceEqual(wav));
        MimoTtsDomain.ScalePcmWave(decoded, 50);
        Assert.Equal((short)500, BinaryPrimitives.ReadInt16LittleEndian(decoded.AsSpan(44, 2)));
        Assert.Equal((short)-500, BinaryPrimitives.ReadInt16LittleEndian(decoded.AsSpan(46, 2)));
        Assert.Throws<WinException>(() => MimoTtsDomain.ScalePcmWave([1, 2, 3], 100));
        byte[] corrupt = (byte[])wav.Clone();
        corrupt[40] = 255;
        Assert.Throws<WinException>(() => MimoTtsDomain.ScalePcmWave(corrupt, 100));
        int actions = 0;
        var r = MimoTtsDomain.Execute("hello", "mimo_default", null, 0, 50, false,
            (_, _, _) => { actions++; return (byte[])wav.Clone(); },
            audio => { actions++; Assert.Equal((short)500, BinaryPrimitives.ReadInt16LittleEndian(audio.AsSpan(44, 2))); });
        Assert.Equal(2, actions);
        Assert.True(r["spoken"]!.GetValue<bool>());
    }

}
