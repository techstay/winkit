using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal static class MimoTtsDomain
{
    internal const string Model = "mimo-v2.5-tts";
    internal const string DefaultVoice = "mimo_default";
    internal const string DefaultStyle = "自然清晰、节奏流畅的口语风格";
    private const string Endpoint = "https://api.xiaomimimo.com/v1/chat/completions";
    private static readonly string[] Names = ["mimo_default", "冰糖", "茉莉", "苏打", "白桦", "Chloe", "Mia", "Milo", "Dean"];

    public static JsonNode Voices()
    {
        var voices = new JsonArray();
        foreach (var name in Names) voices.Add(new JsonObject { ["name"] = name, ["default"] = name == DefaultVoice });
        return new JsonObject { ["engine"] = "mimo", ["model"] = Model, ["voices"] = voices, ["count"] = voices.Count };
    }

    internal static string ResolveVoice(string? voice) => voice is null ? DefaultVoice :
        Names.FirstOrDefault(n => string.Equals(n, voice, StringComparison.OrdinalIgnoreCase))
        ?? throw WinException.NotFound("MiMo voice; run `winkit tts voices --engine mimo`");

    internal static JsonNode Execute(string text, string? voice, string? style, int rate, int volume, bool dryRun,
        Func<string, string, string, byte[]> synthesize, Action<byte[]> play)
    {
        TtsDomain.Validate(text, voice, rate, volume);
        if (text.Length > 3000) throw WinException.InvalidInput("MiMo text must not exceed 3000 UTF-16 characters per request");
        if (style is not null && (string.IsNullOrWhiteSpace(style) || style.Length > 500))
            throw WinException.InvalidInput("MiMo style must contain 1 to 500 UTF-16 characters");
        string selected = ResolveVoice(voice);
        string instruction = style ?? DefaultStyle;
        if (rate != 0)
            instruction += rate < 0 ? $"。请适当放慢语速，程度 {-rate}/10。" : $"。请适当加快语速，程度 {rate}/10。";
        var details = new JsonObject {
            ["engine"] = "mimo", ["model"] = Model, ["voice"] = selected,
            ["rate"] = rate, ["volume"] = volume, ["characters"] = text.Length,
            ["network_required"] = true,
        };
        // Preview does not read credentials, make a request, synthesize, or play.
        if (dryRun) return new JsonObject { ["intended"] = details, ["dry_run"] = true };
        byte[] wave = synthesize(text, selected, instruction);
        ScalePcmWave(wave, volume);
        play(wave);
        details["spoken"] = true;
        return details;
    }

    public static JsonNode Speak(string text, string? voice, string? style, int rate, int volume, bool dryRun)
        => Execute(text, voice, style, rate, volume, dryRun, Synthesize, PlayWave);

    private static string GetKey()
    {
        string? env = Environment.GetEnvironmentVariable("MIMO_API_KEY");
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        // Read only the user-authorized existing MiMo entry, never echo its value or
        // source unrelated dotenv variables, and don't trust a working-directory .env.
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "secrets", ".env");
        try
        {
            if (File.Exists(path))
            {
                foreach (var line in File.ReadLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq < 0 || !line[..eq].Trim().Equals("MIMO_API_KEY", StringComparison.Ordinal)) continue;
                    string value = line[(eq + 1)..].Trim().Trim('"', '\'');
                    if (!string.IsNullOrWhiteSpace(value)) return value;
                }
            }
        }
        catch (IOException) { throw WinException.Io("could not read MiMo credential configuration"); }
        catch (UnauthorizedAccessException) { throw WinException.AccessDenied("could not read MiMo credential configuration"); }
        throw WinException.InvalidInput("MIMO_API_KEY is not configured; set the environment variable or existing user secrets .env");
    }

    internal static JsonObject Payload(string text, string voice, string style) => new()
    {
        ["model"] = Model,
        ["messages"] = new JsonArray(
            new JsonObject { ["role"] = "user", ["content"] = style },
            new JsonObject { ["role"] = "assistant", ["content"] = text }),
        ["audio"] = new JsonObject { ["voice"] = voice, ["format"] = "wav" },
    };

    private static byte[] Synthesize(string text, string voice, string style)
    {
        // The key must only go to the pinned Xiaomi endpoint. Don't follow redirects
        // and don't auto-retry chargeable calls or select a different/paid model.
        string key = GetKey();
        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(100), MaxResponseContentBufferSize = 32 * 1024 * 1024 };
        using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        request.Content = new StringContent(Payload(text, voice, style).ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var response = client.SendAsync(request).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw WinException.Io($"MiMo TTS HTTP {(int)response.StatusCode}; no automatic retry");
            using var doc = JsonDocument.Parse(response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            return DecodeAudio(doc.RootElement);
        }
        catch (HttpRequestException) { throw WinException.Io("MiMo TTS network request failed"); }
        catch (OperationCanceledException) { throw WinException.Io("MiMo TTS request timed out"); }
        catch (JsonException) { throw WinException.Io("MiMo TTS returned invalid JSON"); }
    }

    internal static byte[] DecodeAudio(JsonElement root)
    {
        try
        {
            var value = root.GetProperty("choices")[0].GetProperty("message").GetProperty("audio").GetProperty("data");
            string? b64 = value.GetString();
            if (string.IsNullOrEmpty(b64)) throw new FormatException();
            return Convert.FromBase64String(b64);
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException or FormatException)
        {
            throw WinException.Io("MiMo TTS response did not contain valid base64 WAV audio");
        }
    }

    internal static void ScalePcmWave(byte[] wave, int volume)
    {
        if (wave.Length < 44 || !wave.AsSpan(0, 4).SequenceEqual("RIFF"u8)
            || !wave.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            throw WinException.Io("MiMo TTS returned invalid WAV audio");
        var riffSize = BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(4, 4));
        if (riffSize > wave.Length - 8 || riffSize < 36) throw WinException.Io("MiMo WAV has invalid RIFF size");
        int end = checked((int)riffSize + 8);
        bool pcm16 = false;
        int dataStart = -1, dataSize = 0;
        for (int p = 12; p <= end - 8;)
        {
            var id = wave.AsSpan(p, 4);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan(p + 4, 4));
            int start = p + 8;
            if (size > end - start) throw WinException.Io("MiMo WAV chunk exceeds audio buffer");
            if (id.SequenceEqual("fmt "u8) && size >= 16)
            {
                pcm16 = BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(start, 2)) == 1
                    && BinaryPrimitives.ReadUInt16LittleEndian(wave.AsSpan(start + 14, 2)) == 16;
            }
            if (id.SequenceEqual("data"u8)) { dataStart = start; dataSize = (int)size; }
            long next = start + (long)size + (size & 1);
            if (next > end) throw WinException.Io("MiMo WAV has truncated chunk padding");
            p = (int)next;
        }
        if (!pcm16 || dataStart < 0 || dataSize == 0 || (dataSize & 1) != 0)
            throw WinException.Io("MiMo WAV must contain non-empty 16-bit PCM audio");
        if (volume == 100) return;
        for (int i = dataStart; i < dataStart + dataSize; i += 2)
        {
            short sample = BinaryPrimitives.ReadInt16LittleEndian(wave.AsSpan(i, 2));
            BinaryPrimitives.WriteInt16LittleEndian(wave.AsSpan(i, 2), (short)(sample * volume / 100));
        }
    }

    private static void PlayWave(byte[] wave)
    {
        // Native synchronous memory playback; no temp files / ffplay / master-volume change.
        GCHandle handle = GCHandle.Alloc(wave, GCHandleType.Pinned);
        try
        {
            const uint SndMemory = 0x0004, SndNoDefault = 0x0002;
            if (!PlaySoundW(handle.AddrOfPinnedObject(), IntPtr.Zero, SndMemory | SndNoDefault))
                throw WinException.Io("Windows WAV playback failed");
        }
        finally { handle.Free(); }
    }

    [DllImport("winmm.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySoundW(IntPtr sound, IntPtr module, uint flags);
}
