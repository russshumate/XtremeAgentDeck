using System.Collections.Immutable;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>The Masking section of the settings: extra words and patterns to hide from anything that leaves the host.</summary>
/// <param name="Words">Words to hide wherever they appear, such as customer names and internal host names.</param>
/// <param name="Patterns">Regular expressions to hide, for shapes the built-in ones miss.</param>
public sealed record MaskingSettings(ImmutableList<string>? Words = null, ImmutableList<string>? Patterns = null)
{
    public const string Section = "masking";

    public ImmutableList<string> WordList => Words ?? [];

    public ImmutableList<string> PatternList => Patterns ?? [];
}

/// <summary>
/// Hides secrets in text before it leaves the host: API keys, tokens, private keys, connection strings, passwords in
/// addresses, and the host's own list of words and patterns. Each is replaced by a marked placeholder such as
/// "[hidden: API key]", so the reader knows something was there.
/// </summary>
public sealed partial class SecretMasker
{
    private readonly ImmutableList<(Regex Pattern, Func<Match, string> Replace)> _rules;

    public SecretMasker(MaskingSettings? settings = null)
    {
        var rules = BuiltIn().ToList();
        settings ??= new MaskingSettings();
        foreach (var word in settings.WordList.Select(w => w.Trim()).Where(w => w.Length >= 2))
        {
            rules.Add((new Regex($@"(?<![\w]){Regex.Escape(word)}(?![\w])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)),
                _ => Hidden("name")));
        }

        foreach (var pattern in settings.PatternList.Where(p => p.Trim().Length > 0))
        {
            try
            {
                rules.Add((new Regex(pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)), _ => Hidden("custom")));
            }
            catch (ArgumentException)
            {
                // A pattern that doesn't parse is skipped; Settings says so when it is saved.
            }
        }

        _rules = [.. rules];
    }

    /// <summary>A masker with only the built-in shapes.</summary>
    public static SecretMasker Default { get; } = new();

    /// <summary>The placeholder for something hidden.</summary>
    public static string Hidden(string what) => $"[hidden: {what}]";

    /// <summary>True when a pattern is a valid regular expression.</summary>
    public static bool IsValidPattern(string pattern)
    {
        try
        {
            _ = new Regex(pattern);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>The text with every secret replaced.</summary>
    public string Mask(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        foreach (var (pattern, replace) in _rules)
        {
            try
            {
                text = pattern.Replace(text, m => replace(m));
            }
            catch (RegexMatchTimeoutException)
            {
                // A pattern that takes too long hides the whole text rather than let it through.
                return Hidden("text");
            }
        }

        return text;
    }

    public CardData Mask(CardData card) => card with
    {
        Title = Mask(card.Title),
        Detail = Mask(card.Detail),
        FirstPrompt = Mask(card.FirstPrompt),
        PauseNote = Mask(card.PauseNote),
        Folder = Mask(card.Folder),
        Branch = Mask(card.Branch),
        Project = Mask(card.Project),
        Question = card.Question is { } question ? Mask(question) : null,
    };

    public DetailsData Mask(DetailsData details) => details with
    {
        Card = Mask(details.Card),
        Timeline = [.. details.Timeline.Select(t => t with { Text = Mask(t.Text) })],
        Messages = [.. details.Messages.Select(m => m with { Text = Mask(m.Text) })],
        Review = details.Review is { } review
            ? review with
            {
                Files = [.. review.Files.Select(f => f with { Patch = Mask(f.Patch), Path = Mask(f.Path) })],
                PullRequest = review.PullRequest is { } pr ? pr with { Comments = [.. pr.Comments.Select(c => c with { Body = Mask(c.Body) })] } : null,
            }
            : null,
    };

    /// <summary>The daily history with every title, folder and branch in it masked.</summary>
    public Dashboard.DailyHistory Mask(Dashboard.DailyHistory history) => history with
    {
        Tickets = [.. history.Tickets.Select(t => t with { Title = Mask(t.Title), Project = Mask(t.Project) })],
        Sessions = [.. history.Sessions.Select(s => s with { Title = Mask(s.Title), Project = Mask(s.Project), Folder = Mask(s.Folder), Branch = Mask(s.Branch) })],
        PullRequests = [.. history.PullRequests.Select(p => p with { Title = Mask(p.Title), Project = Mask(p.Project), Folder = Mask(p.Folder), Branch = Mask(p.Branch) })],
    };

    public Approval Mask(Approval approval) => approval with
    {
        Title = Mask(approval.Title),
        Project = Mask(approval.Project),
        Request = Mask(approval.Request),
        Context = Mask(approval.Context),
    };

    /// <summary>A message on its way to a companion, with every text in it masked.</summary>
    public HostMessage Mask(HostMessage message) => message switch
    {
        BoardSnapshot s => s with { Cards = [.. s.Cards.Select(Mask)] },
        BoardDelta d => d with { Changed = [.. d.Changed.Select(Mask)] },
        DetailsReply { Details: { } details } r => r with { Details = Mask(details) },
        ApprovalsUpdate a => a with { Approvals = [.. a.Approvals.Select(Mask)] },
        CommandReply r => r with { Result = r.Result with { Message = Mask(r.Result.Message) } },
        HostNotice n => n with { Text = Mask(n.Text) },
        HistoryReply { History: { } history } h => h with { History = Mask(history) },
        _ => message,
    };

    private static IEnumerable<(Regex, Func<Match, string>)> BuiltIn()
    {
        // Whole private keys first, before any rule could cut into them.
        yield return (PrivateKey(), _ => Hidden("private key"));

        // Credentials inside addresses: keep the user and host, hide the password.
        yield return (UrlPassword(), m => $"{m.Groups[1].Value}{Hidden("password")}@");

        // Connection strings and settings: keep the name, hide the value.
        yield return (NamedSecret(), m => $"{m.Groups[1].Value}{Hidden(KindOf(m.Groups[2].Value))}");

        // Authorization headers.
        yield return (Bearer(), m => $"{m.Groups[1].Value}{Hidden("token")}");

        // Token shapes that announce themselves.
        yield return (KnownToken(), _ => Hidden("API key"));
        yield return (Jwt(), _ => Hidden("token"));
    }

    private static string KindOf(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.Contains("pass") || lower == "pwd" ? "password"
            : lower.Contains("token") ? "token"
            : lower.Contains("key") ? "API key"
            : "secret";
    }

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|$)", RegexOptions.None, 200)]
    private static partial Regex PrivateKey();

    [GeneratedRegex(@"\b([a-zA-Z][a-zA-Z0-9+.\-]*://[^\s:/@]+:)[^\s@/]+@", RegexOptions.None, 200)]
    private static partial Regex UrlPassword();

    // password=…, Pwd=…, AccountKey=…, "api_key": "…", CLIENT_SECRET=…, auth_token: …
    [GeneratedRegex(@"(?i)(""?\b([a-z0-9_.\-]{0,40}?(?:password|passwd|pwd|secret|token|api[_\-]?key|access[_\-]?key|account[_\-]?key|shared[_\-]?access[_\-]?key|private[_\-]?key|client[_\-]?secret))""?\s*[:=]\s*""?)(?!\[hidden)[^\s""';,]{4,}", RegexOptions.None, 200)]
    private static partial Regex NamedSecret();

    [GeneratedRegex(@"(?i)(\b(?:bearer|basic)\s+)[A-Za-z0-9._~+/\-]{12,}=*", RegexOptions.None, 200)]
    private static partial Regex Bearer();

    // AWS, GitHub, GitLab, Slack, Anthropic, OpenAI-style, Atlassian, Google, Stripe, npm.
    [GeneratedRegex(@"\b(?:AKIA[0-9A-Z]{16}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{22,}|glpat-[A-Za-z0-9_\-]{20,}|xox[abposr]-[A-Za-z0-9\-]{10,}|sk-ant-[A-Za-z0-9_\-]{20,}|sk-(?:proj-)?[A-Za-z0-9_\-]{32,}|ATATT[A-Za-z0-9_\-=]{20,}|AIza[0-9A-Za-z_\-]{35}|[sr]k_(?:live|test)_[0-9a-zA-Z]{16,}|npm_[A-Za-z0-9]{36})\b", RegexOptions.None, 200)]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{8,}\.eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}\b", RegexOptions.None, 200)]
    private static partial Regex Jwt();
}
