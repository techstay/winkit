using System.Text.Json.Nodes;

namespace WinKit.Core;

public enum WinErrorKind
{
    NotFound,
    AccessDenied,
    InvalidInput,
    Win32,
    Unsupported,
    Io,
    Cancelled,
}

/// <summary>
/// Typed error model matching the public WinKit JSON contract and exit codes.
/// </summary>
public sealed class WinError
{
    public WinErrorKind Kind { get; }
    public string Detail { get; }
    public string? Win32Api { get; }
    public uint Win32Code { get; }

    private WinError(WinErrorKind kind, string detail, string? win32Api = null, uint win32Code = 0)
    {
        Kind = kind;
        Detail = detail;
        Win32Api = win32Api;
        Win32Code = win32Code;
    }

    public static WinError NotFound(string detail) => new(WinErrorKind.NotFound, detail);
    public static WinError AccessDenied(string detail) => new(WinErrorKind.AccessDenied, detail);
    public static WinError InvalidInput(string detail) => new(WinErrorKind.InvalidInput, detail);
    public static WinError Win32(string api, uint code) => new(WinErrorKind.Win32, string.Empty, api, code);
    public static WinError Unsupported(string detail) => new(WinErrorKind.Unsupported, detail);
    public static WinError Io(string detail) => new(WinErrorKind.Io, detail);
    public static WinError Cancelled() => new(WinErrorKind.Cancelled, string.Empty);

    public string Code => Kind switch
    {
        WinErrorKind.NotFound => "NOT_FOUND",
        WinErrorKind.AccessDenied => "ACCESS_DENIED",
        WinErrorKind.InvalidInput => "INVALID_INPUT",
        WinErrorKind.Unsupported => "UNSUPPORTED",
        WinErrorKind.Io => "IO_ERROR",
        WinErrorKind.Cancelled => "CANCELLED",
        WinErrorKind.Win32 => Win32Code switch
        {
            2 or 3 => "NOT_FOUND",
            5 => "ACCESS_DENIED",
            _ => "WIN32_ERROR",
        },
        _ => "IO_ERROR",
    };

    public int ExitCode => Kind == WinErrorKind.Cancelled
        ? 130
        : Code switch
        {
            "INVALID_INPUT" => 2,
            "ACCESS_DENIED" => 3,
            "NOT_FOUND" => 4,
            "UNSUPPORTED" => 5,
            _ => 1,
        };

    public string Message => Kind switch
    {
        WinErrorKind.NotFound => $"not found: {Detail}",
        WinErrorKind.AccessDenied => $"access denied: {Detail}",
        WinErrorKind.InvalidInput => $"invalid input: {Detail}",
        WinErrorKind.Win32 => $"{Win32Api} failed with win32 error {Win32Code}",
        WinErrorKind.Unsupported => $"unsupported: {Detail}",
        WinErrorKind.Io => Detail,
        WinErrorKind.Cancelled => "cancelled by user",
        _ => Detail,
    };

    public string? Hint => Kind switch
    {
        WinErrorKind.NotFound => "check the identifier with the matching `list` command",
        WinErrorKind.AccessDenied => "this needs administrator rights, or the override flag the message names",
        WinErrorKind.Win32 when Win32Code == 5 => "this needs administrator rights, or the override flag the message names",
        WinErrorKind.Win32 when Win32Code is 2 or 3 => "verify the target exists",
        WinErrorKind.Unsupported => "the host does not offer this capability; `winkit doctor` maps what works",
        WinErrorKind.InvalidInput => "run `winkit schema` for the expected shape",
        _ => null,
    };

    public bool Retryable => Code is "WIN32_ERROR" or "IO_ERROR";

    public JsonObject ToBodyJson()
    {
        var obj = new JsonObject
        {
            ["code"] = Code,
            ["message"] = Message,
        };
        if (Hint is not null)
        {
            obj["hint"] = Hint;
        }
        obj["retryable"] = Retryable;
        return obj;
    }

    public override string ToString() => Message;
}

public sealed class WinException : Exception
{
    public WinError Error { get; }

    public WinException(WinError error) : base(error.Message)
    {
        Error = error;
    }

    public static WinException NotFound(string detail) => new(WinError.NotFound(detail));
    public static WinException AccessDenied(string detail) => new(WinError.AccessDenied(detail));
    public static WinException InvalidInput(string detail) => new(WinError.InvalidInput(detail));
    public static WinException Win32(string api, uint code) => new(WinError.Win32(api, code));
    public static WinException Unsupported(string detail) => new(WinError.Unsupported(detail));
    public static WinException Io(string detail) => new(WinError.Io(detail));
    public static WinException Cancelled() => new(WinError.Cancelled());
}
