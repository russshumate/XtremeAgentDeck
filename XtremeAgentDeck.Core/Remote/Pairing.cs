using System.Collections.Immutable;
using System.Web;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// What a device needs to pair with a host: where to reach it, its public key, and the one-time code. The desktop shows
/// it as a QR code and as a link to copy; a device without a camera can type the address and the code instead.
/// </summary>
/// <param name="Addresses">Where to reach the host: "host:port" for a direct link, or a relay address ("wss://…").</param>
/// <param name="HostKey">The host's public key, as text; empty when typed by hand (the code then proves the host).</param>
/// <param name="Code">The one-time pairing code.</param>
/// <param name="HostName">The host's name, for the companion to show.</param>
public sealed record PairingInvite(ImmutableList<string> Addresses, string HostKey, string Code, string HostName = "")
{
    public const string Scheme = "agentdeck";

    /// <summary>The invite as a link: agentdeck://pair?a=…&amp;k=…&amp;c=…&amp;n=…</summary>
    public string ToLink()
    {
        var query = new List<string> { "a=" + Uri.EscapeDataString(string.Join(",", Addresses)) };
        if (HostKey.Length > 0)
        {
            query.Add("k=" + ToBase64Url(HostKey));
        }

        query.Add("c=" + Uri.EscapeDataString(Code));
        if (HostName.Length > 0)
        {
            query.Add("n=" + Uri.EscapeDataString(HostName));
        }

        return $"{Scheme}://pair?{string.Join("&", query)}";
    }

    /// <summary>Reads an invite link; null when the text isn't one.</summary>
    public static PairingInvite? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || !Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
            || !uri.Scheme.Equals(Scheme, StringComparison.OrdinalIgnoreCase) || !uri.Host.Equals("pair", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var query = HttpUtility.ParseQueryString(uri.Query);
        var addresses = (query["a"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToImmutableList();
        var code = query["c"] ?? "";
        var key = query["k"] is { Length: > 0 } k ? FromBase64Url(k) : "";
        if (addresses.IsEmpty || PairingCode.Normalize(code).Length < 8 || key is null)
        {
            return null;
        }

        return new PairingInvite(addresses, key, code, query["n"] ?? "");
    }

    /// <summary>The host's key as bytes; null when the invite was typed and doesn't carry it.</summary>
    public byte[]? HostKeyBytes => HostKey.Length > 0 ? Convert.FromBase64String(HostKey) : null;

    /// <summary>The WebSocket address for one of <see cref="Addresses"/>.</summary>
    public static Uri LinkAddress(string address) =>
        address.Contains("://", StringComparison.Ordinal) ? new Uri(address) : new Uri($"ws://{address}/link");

    private static string ToBase64Url(string base64) => base64.TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string? FromBase64Url(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        base64 += new string('=', (4 - base64.Length % 4) % 4);
        try
        {
            return Convert.FromBase64String(base64).Length == 32 ? base64 : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }
}

/// <summary>
/// The time while the desktop shows a pairing code. Pairing works only while it is open: the code is good for one
/// device and a few minutes, and a handful of wrong tries closes it.
/// </summary>
public sealed class PairingWindow(TimeProvider time)
{
    /// <summary>How long a code is good for.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>Wrong tries before the window closes.</summary>
    public const int MaxFailures = 5;

    private readonly object _gate = new();
    private string? _code;
    private DateTimeOffset _expires;
    private int _failures;

    /// <summary>Raised when the window opens or closes, and when a device pairs.</summary>
    public event EventHandler? Changed;

    /// <summary>The code on screen, while the window is open.</summary>
    public string? Code
    {
        get
        {
            lock (_gate)
            {
                return IsOpenLocked ? _code : null;
            }
        }
    }

    /// <summary>When the code stops working.</summary>
    public DateTimeOffset Expires
    {
        get
        {
            lock (_gate)
            {
                return _expires;
            }
        }
    }

    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return IsOpenLocked;
            }
        }
    }

    private bool IsOpenLocked => _code is not null && time.GetUtcNow() < _expires;

    /// <summary>What the device that pairs now may do.</summary>
    public DeviceAccess Access { get; private set; } = DeviceAccess.FullControl;

    /// <summary>For a read-only pairing, the part of the board it may see; every session when null.</summary>
    public Board.BoardScope? Shares { get; private set; }

    /// <summary>Opens the window with a new code for one of your own devices; any earlier code stops working.</summary>
    public string Open() => Open(DeviceAccess.FullControl, null);

    /// <summary>
    /// Opens the window with a new code, for a device with the access given: your own (full control), or a
    /// teammate's (read-only, seeing only the scope shared). Any earlier code stops working.
    /// </summary>
    public string Open(DeviceAccess access, Board.BoardScope? shares)
    {
        lock (_gate)
        {
            Access = access;
            Shares = access == DeviceAccess.ReadOnly ? shares : null;
            _code = PairingCode.Create();
            _expires = time.GetUtcNow() + Lifetime;
            _failures = 0;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return _code;
    }

    /// <summary>Closes the window: the code stops working.</summary>
    public void Close()
    {
        lock (_gate)
        {
            _code = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Uses up the code: one device has paired with it.</summary>
    public bool TryUse(string code)
    {
        lock (_gate)
        {
            if (!IsOpenLocked || PairingCode.Normalize(code) != PairingCode.Normalize(_code!))
            {
                return false;
            }

            _code = null;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Counts a wrong try; enough of them close the window.</summary>
    public void Fail()
    {
        var closed = false;
        lock (_gate)
        {
            if (++_failures >= MaxFailures && _code is not null)
            {
                _code = null;
                closed = true;
            }
        }

        if (closed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
