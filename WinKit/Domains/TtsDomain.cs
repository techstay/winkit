using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal static class TtsDomain
{
    internal sealed record VoiceInfo(string Id, string Name, string? Language, bool IsDefault);

    internal static void Validate(string text, string? selector, int rate, int volume)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0'))
            throw WinException.InvalidInput("speech text must be nonempty and contain no NUL characters");
        if (text.Length > 50_000)
            throw WinException.InvalidInput("speech text must not exceed 50000 UTF-16 characters");
        if (selector is not null && string.IsNullOrWhiteSpace(selector))
            throw WinException.InvalidInput("--voice cannot be empty");
        if (rate is < -10 or > 10)
            throw WinException.InvalidInput("--rate must be between -10 and 10");
        if (volume is < 0 or > 100)
            throw WinException.InvalidInput("--volume must be between 0 and 100");
    }

    internal static int SelectVoice(IReadOnlyList<VoiceInfo> voices, string? selector)
    {
        if (voices.Count == 0)
            throw WinException.Unsupported("no Windows SAPI desktop voices are available; install a desktop speech voice");
        if (selector is null)
        {
            for (int i = 0; i < voices.Count; i++)
                if (voices[i].IsDefault) return i;
            throw WinException.Unsupported("the default Windows SAPI voice is unavailable; select --voice explicitly");
        }

        var exact = Enumerable.Range(0, voices.Count).Where(i =>
            string.Equals(voices[i].Id, selector, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length == 1) return exact[0];
        var names = Enumerable.Range(0, voices.Count).Where(i =>
            string.Equals(voices[i].Name, selector, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (names.Length == 1) return names[0];
        var matches = names.Length > 1 ? names : Enumerable.Range(0, voices.Count).Where(i =>
            voices[i].Name.Contains(selector, StringComparison.OrdinalIgnoreCase)
            || voices[i].Id.Contains(selector, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 1) return matches[0];
        if (matches.Length > 1)
            throw WinException.InvalidInput("voice selector is ambiguous; use an exact ID from `winkit tts voices`");
        throw WinException.NotFound("voice; run `winkit tts voices` to list installed voices");
    }

    private static JsonObject VoiceJson(VoiceInfo voice) => new()
    {
        ["id"] = voice.Id,
        ["name"] = voice.Name,
        ["language"] = voice.Language,
        ["default"] = voice.IsDefault,
    };

    internal static JsonNode ExecuteSpeech(
        string text, string? selector, int rate, int volume, bool dryRun,
        IReadOnlyList<VoiceInfo> voices, Action<int, string, int, int> speak)
    {
        Validate(text, selector, rate, volume);
        int index = SelectVoice(voices, selector);
        var details = new JsonObject
        {
            ["voice"] = VoiceJson(voices[index]),
            ["rate"] = rate,
            ["volume"] = volume,
            ["characters"] = text.Length,
        };
        // TTS is transient: no persistent audit, and never echo the spoken text.
        if (dryRun)
            return new JsonObject { ["intended"] = details, ["dry_run"] = true };
        speak(index, text, rate, volume);
        details["spoken"] = true;
        return details;
    }

    public static JsonNode Voices()
    {
        using var speech = new SapiSession();
        var array = new JsonArray();
        foreach (var voice in speech.Voices) array.Add(VoiceJson(voice));
        return new JsonObject { ["voices"] = array, ["count"] = array.Count };
    }

    public static JsonNode Speak(string text, string? selector, int rate, int volume, bool dryRun)
    {
        // Validate before activating the native speech engine.
        Validate(text, selector, rate, volume);
        using var speech = new SapiSession();
        return ExecuteSpeech(text, selector, rate, volume, dryRun, speech.Voices, speech.Speak);
    }

    private sealed class SapiSession : IDisposable
    {
        private object? voice;
        private object? tokens;
        public IReadOnlyList<VoiceInfo> Voices { get; }

        public SapiSession()
        {
            try
            {
                var type = Type.GetTypeFromProgID("SAPI.SpVoice");
                if (type is null) throw WinException.Unsupported("Windows SAPI is unavailable");
                voice = Activator.CreateInstance(type)
                    ?? throw WinException.Unsupported("could not create Windows SAPI voice");
                dynamic sapi = voice;
                tokens = sapi.GetVoices("", "");
                dynamic collection = tokens!;
                int count = collection.Count;
                string? defaultId = null;
                object? defaultToken = null;
                try
                {
                    defaultToken = sapi.Voice;
                    if (defaultToken is not null) defaultId = (string)((dynamic)defaultToken).Id;
                }
                catch (COMException) { /* An explicit voice may still be usable. */ }
                finally { Release(defaultToken); }

                var list = new List<VoiceInfo>(count);
                for (int i = 0; i < count; i++)
                {
                    object? token = null;
                    try
                    {
                        token = collection.Item(i);
                        dynamic t = token!;
                        string id = t.Id;
                        string name = t.GetDescription(0);
                        string? language = null;
                        try { language = t.GetAttribute("Language"); }
                        catch (COMException) { /* Optional SAPI token metadata. */ }
                        list.Add(new(id, name, language, string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase)));
                    }
                    finally { Release(token); }
                }
                Voices = list;
            }
            catch (COMException ex)
            {
                Dispose();
                throw Translate(ex);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Speak(int index, string text, int rate, int volume)
        {
            object? token = null;
            string step = "get token";
            try
            {
                dynamic sapi = voice!;
                token = ((dynamic)tokens!).Item(index);
                step = "assign voice";
                if (!Voices[index].IsDefault) sapi.Voice = (dynamic)token!;
                step = "set rate";
                sapi.Rate = rate;
                step = "set volume";
                sapi.Volume = volume;
                step = "speak";
                // Synchronous output to the default audio device. SVSFIsNotXML = 16.
                sapi.Speak(text, 16);
            }
            catch (COMException ex) { throw WinException.Io($"Windows SAPI {step} failed (0x{ex.HResult:X8})"); }
            finally { Release(token); }
        }

        private static WinException Translate(COMException ex) => unchecked((uint)ex.HResult) switch
        {
            0x80045039 or 0x8004503A or 0x80040154 =>
                WinException.Unsupported($"Windows SAPI voice tokens unavailable (0x{ex.HResult:X8}); check installed desktop voices and interactive session"),
            0x80070005 => WinException.AccessDenied("Windows SAPI access denied"),
            _ => WinException.Io($"Windows SAPI failed (0x{ex.HResult:X8})"),
        };

        private static void Release(object? value)
        {
            if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }

        public void Dispose()
        {
            Release(tokens);
            tokens = null;
            Release(voice);
            voice = null;
        }
    }
}
