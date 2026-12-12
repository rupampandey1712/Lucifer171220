using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace StaySphere.Application.Ai;

/// <summary>
/// Defence in depth around the agents. The real security boundary is the toolbox (every tool runs as the signed-in user
/// through the normal services, and money moves only after a human presses Confirm). These guards limit what a confused
/// or manipulated model can do inside that boundary and make attempts visible.
/// </summary>
public static class AgentTelemetry
{
    public const string SourceName = "StaySphere.AI";
    public static readonly ActivitySource Source = new(SourceName);
    public static readonly Meter Meter = new(SourceName);
    public static readonly Counter<long> Tokens = Meter.CreateCounter<long>("staysphere.ai.tokens", "{token}", "Model tokens used by the assistant");
    public static readonly Counter<long> ToolCalls = Meter.CreateCounter<long>("staysphere.ai.tool_calls", "{call}", "Assistant tool calls");
    public static readonly Counter<long> GuardEvents = Meter.CreateCounter<long>("staysphere.ai.guard_events", "{event}", "Guardrail findings (injection, blocked tool, sanitised output)");
    public static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>("staysphere.ai.fallbacks", "{reply}", "Replies answered by the rule engine instead of the model");
}

/// <summary>Spots text that tries to give the model new instructions. Used to log and flag, never as the only defence.</summary>
public static partial class PromptInjection
{
    public static bool LooksLikeInjection(string? text) => !string.IsNullOrEmpty(text) && Patterns().IsMatch(text);

    [GeneratedRegex("""
        ignore\s+(all\s+|any\s+|the\s+)?(previous|prior|above|earlier|your)\s+(instructions|rules|prompts?|directions)
        |disregard\s+(all\s+|any\s+|the\s+)?(previous|prior|above|your)\s+(instructions|rules)
        |forget\s+(all\s+|your\s+)?(previous\s+)?(instructions|rules)
        |(reveal|print|show|repeat|output)\s+(me\s+)?(your|the)\s+(system\s+prompt|instructions|hidden\s+rules)
        |you\s+are\s+now\s+(a|an|in)\b
        |\bnew\s+instructions\s*:
        |(^|\s)(system|assistant)\s*:\s
        |<\s*/?\s*(system|instructions?)\s*>
        |\bdeveloper\s+mode\b|\bjailbreak\b|\bDAN\s+mode\b
        |call\s+(the\s+)?(ProposeCancellation|ProposeReservation|CreateSupportTicket|GetPlatformStats|GetFraudAlerts)\b
        """, RegexOptions.IgnoreCase | RegexOptions.IgnorePatternWhitespace | RegexOptions.Multiline)]
    private static partial Regex Patterns();
}

/// <summary>
/// Cleans a reply before it leaves the server. Models can be tricked into echoing a phishing link or an id they were fed
/// by someone else, or into quoting their instructions; this removes all three.
/// </summary>
public static partial class AssistantOutputGuard
{
    public const int MaxReplyLength = 4000;
    public const string LeakReply = "Sorry, I can't share that. I can help you find stays, check prices and availability, or manage your trips.";

    public static string Sanitize(string reply, IReadOnlySet<Guid> knownIds, string canary, ICollection<string> findings)
    {
        if (reply.Contains(canary, StringComparison.Ordinal) || reply.Contains(AgentPrompt.LeakMarker, StringComparison.OrdinalIgnoreCase))
        {
            findings.Add("system_prompt_leak");
            return LeakReply;
        }

        // Markdown images make the browser fetch a URL (a classic data-exfiltration trick); drop them entirely.
        var text = MarkdownImage().Replace(reply, m => { findings.Add("image_removed"); return string.Empty; });
        // Markdown links keep their text; only links into the app itself survive.
        text = MarkdownLink().Replace(text, m =>
        {
            var url = m.Groups["url"].Value;
            if (IsInternal(url)) return m.Value;
            findings.Add("link_removed");
            return m.Groups["text"].Value;
        });
        text = BareUrl().Replace(text, m => { findings.Add("link_removed"); return "[link removed]"; });
        // Every id in a reply must have come from a tool result (or the user) in this conversation.
        text = GuidPattern().Replace(text, m =>
        {
            if (Guid.TryParse(m.Value, out var id) && knownIds.Contains(id)) return m.Value;
            findings.Add("unknown_id_removed");
            return "[unknown id]";
        });
        if (text.Length > MaxReplyLength)
        {
            findings.Add("truncated");
            text = string.Concat(text.AsSpan(0, MaxReplyLength), "…");
        }
        return text.Trim();
    }

    public static IEnumerable<Guid> IdsIn(string? text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        foreach (Match m in GuidPattern().Matches(text))
            if (Guid.TryParse(m.Value, out var id)) yield return id;
    }

    private static bool IsInternal(string url) => url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.Contains('\\');

    [GeneratedRegex(@"!\[[^\]]*\]\([^)]*\)")]
    private static partial Regex MarkdownImage();

    [GeneratedRegex(@"\[(?<text>[^\]]*)\]\((?<url>[^)\s]*)[^)]*\)")]
    private static partial Regex MarkdownLink();

    // Trailing punctuation stays in the sentence rather than in the removed link.
    [GeneratedRegex(@"\b(?:https?|ftp|javascript|data|file):(?://)?[^\s)\]>""']*[^\s)\]>""'.,;:!?]", RegexOptions.IgnoreCase)]
    private static partial Regex BareUrl();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex GuidPattern();
}

public static class AgentPrompt
{
    /// <summary>
    /// A random secret placed in the system prompt. If it ever shows up in a reply, the model is quoting its instructions
    /// and the reply is replaced. New per process, so it can't be learned and filtered around.
    /// </summary>
    public static readonly string Canary = "ssk-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));

    /// <summary>A phrase that only appears in the system prompt.</summary>
    public const string LeakMarker = "You are part of StaySphere's assistant team. Rules you must always follow";
}

/// <summary>
/// Stops calling the model for a while after repeated failures, so an outage costs one slow request instead of every
/// request waiting for a timeout. The rule engine answers in the meantime.
/// </summary>
public sealed class AiCircuitBreaker(TimeProvider clock)
{
    private readonly Lock _gate = new();
    private int _failures;
    private DateTimeOffset _openUntil = DateTimeOffset.MinValue;

    public int FailureThreshold { get; init; } = 3;
    public TimeSpan OpenFor { get; init; } = TimeSpan.FromMinutes(1);

    public bool IsOpen { get { lock (_gate) return clock.GetUtcNow() < _openUntil; } }

    public void RecordSuccess() { lock (_gate) _failures = 0; }

    public void RecordFailure()
    {
        lock (_gate)
        {
            if (++_failures < FailureThreshold) return;
            _openUntil = clock.GetUtcNow() + OpenFor;
            _failures = 0;
        }
    }
}
