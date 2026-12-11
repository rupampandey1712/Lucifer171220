using System.Numerics;
using System.Text.RegularExpressions;
using StaySphere.Domain.Engagement;

namespace StaySphere.Application.Trust;

/// <summary>Result of screening one message.</summary>
/// <param name="Text">The text to store: contact details replaced with <see cref="MessageScreening.Hidden"/> when masked.</param>
/// <param name="ContactKinds">Kinds of contact details found ("email", "phone", "link"), whether or not they were masked.</param>
/// <param name="PaymentSignals">Off-platform payment phrases found (e.g. "bank transfer", "gift card").</param>
public sealed record MessageScreen(string Text, MessageSafety Safety, IReadOnlyList<string> ContactKinds, IReadOnlyList<string> PaymentSignals)
{
    public bool HasContact => ContactKinds.Count > 0;
    public bool AsksOffPlatformPayment => PaymentSignals.Count > 0;
}

/// <summary>
/// Rule-based screening of guest ↔ host messages for the two classic rental scams: moving the conversation off the
/// platform (so it can't be moderated) and taking payment outside it (so it isn't protected). Deliberately simple and
/// explainable — it masks and warns, a person decides on anything more.
/// </summary>
public static partial class MessageScreening
{
    public const string Hidden = "[contact hidden]";

    // Phrases that only make sense as a request to pay or book outside the platform.
    private static readonly (string Label, Regex Pattern)[] StrongPayment =
    [
        ("Western Union", Rx(@"\bwestern\s*union\b")),
        ("MoneyGram", Rx(@"\bmoney\s*gram\b")),
        ("wire transfer", Rx(@"\bwire\s*(?:transfer|the\s+money|me)\b")),
        ("bank transfer", Rx(@"\bbank\s*(?:transfer|deposit|details|account\s+details)\b")),
        ("IBAN/SWIFT", Rx(@"\b(?:iban|swift\s*code|routing\s*number|sort\s*code)\b")),
        ("gift card", Rx(@"\b(?:gift|steam|itunes|apple|google\s*play|amazon)\s*cards?\b")),
        ("pay directly", Rx(@"\bpay(?:ment)?\s+(?:me\s+|us\s+|the\s+owner\s+)?(?:directly|outside|off[\s-](?:the\s+)?(?:app|site|platform))\b")),
        ("book directly", Rx(@"\bbook\s+(?:with\s+(?:me|us)\s+)?(?:directly|outside|off[\s-](?:the\s+)?(?:app|site|platform))\b")),
        ("outside the platform", Rx(@"\b(?:outside|off)\s+(?:of\s+)?(?:the\s+)?(?:app|platform|website|staysphere)\b")),
        ("avoid the fees", Rx(@"\b(?:avoid|skip|save\s+(?:on\s+)?)\s*(?:the\s+)?(?:service\s+|platform\s+|booking\s+)?fees?\b")),
    ];

    // Payment apps/currencies that are fine to mention ("I work in crypto") unless the message is about paying.
    private static readonly (string Label, Regex Pattern)[] WeakPayment =
    [
        ("PayPal", Rx(@"\bpay\s*pal\b")),
        ("Zelle", Rx(@"\bzelle\b")),
        ("Venmo", Rx(@"\bvenmo\b")),
        ("Cash App", Rx(@"\bcash\s*app\b")),
        ("Revolut", Rx(@"\brevolut\b")),
        ("crypto", Rx(@"\b(?:crypto(?:currency)?|bitcoin|btc|usdt|tether|ethereum|eth)\b")),
    ];

    private static readonly Regex PaymentContext = Rx(@"\b(?:pay|paid|paying|payment|send|sent|transfer|deposit|money|price|fee|fees|wallet|cash|discount|cheaper)\b");

    [GeneratedRegex(@"[A-Z0-9._%+-]+@[A-Z0-9.-]+\.[A-Z]{2,}|\b[A-Z0-9._%+-]+\s*[\(\[]\s*at\s*[\)\]]\s*[A-Z0-9-]+\s*[\(\[]\s*dot\s*[\)\]]\s*[A-Z]{2,}\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Email();

    // A run of digits with the usual separators; counted as a phone number only with 9+ digits so dates
    // ("2026-12-11"), prices and booking references stay readable.
    [GeneratedRegex(@"(?<![\w])\+?\(?\d[\d\s().-]{6,}\d(?![\w])", RegexOptions.CultureInvariant, 200)]
    private static partial Regex PhoneCandidate();

    // Check-in/check-out dates ("2030-05-01 2030-05-04") are digit runs too — never treat them as a phone number.
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}(?:\s+\d{4}-\d{2}-\d{2})*$", RegexOptions.CultureInvariant, 200)]
    private static partial Regex IsoDates();

    [GeneratedRegex(@"\b(?:https?://|www\.)[^\s<>""]+|\b[a-z0-9][a-z0-9-]*(?:\.[a-z0-9-]+)*\.(?:com|net|org|io|me|ly|co|app|link|info|biz|xyz|site|online|ru|cn)(?:/[^\s<>""]*)?(?![\w.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 200)]
    private static partial Regex Link();

    private static Regex Rx(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(200));

    /// <param name="maskContacts">Hide emails, phone numbers and links (there's no confirmed booking between the two yet).</param>
    public static MessageScreen Screen(string text, bool maskContacts)
    {
        var kinds = new List<string>();
        var masked = text;

        masked = Replace(masked, Email(), "email", kinds, maskContacts, _ => true);
        masked = Replace(masked, Link(), "link", kinds, maskContacts, m => !IsOwnDomain(m.Value));
        masked = Replace(masked, PhoneCandidate(), "phone", kinds, maskContacts,
            m => m.Value.Count(char.IsAsciiDigit) >= 9 && !IsoDates().IsMatch(m.Value.Trim()));

        var signals = StrongPayment.Where(p => p.Pattern.IsMatch(text)).Select(p => p.Label).ToList();
        if (PaymentContext.IsMatch(text))
            signals.AddRange(WeakPayment.Where(p => p.Pattern.IsMatch(text)).Select(p => p.Label));

        var safety = MessageSafety.None;
        if (maskContacts && kinds.Count > 0) safety |= MessageSafety.ContactMasked;
        if (signals.Count > 0) safety |= MessageSafety.OffPlatformPayment;
        return new MessageScreen(masked, safety, kinds.Distinct().ToList(), signals.Distinct().ToList());
    }

    private static string Replace(string input, Regex regex, string kind, List<string> kinds, bool mask, Func<Match, bool> counts) =>
        regex.Replace(input, m =>
        {
            if (!counts(m)) return m.Value;
            kinds.Add(kind);
            return mask ? Hidden : m.Value;
        });

    [GeneratedRegex(@"\[#(\d{1,3})\]", RegexOptions.CultureInvariant, 200)]
    private static partial Regex Placeholder();

    /// <summary>
    /// Swaps contact details (and the <see cref="Hidden"/> marker) for numbered placeholders — <c>[#1]</c>, <c>[#2]</c> —
    /// before text goes to a translation model, so they're never sent to it and come back exactly as written.
    /// </summary>
    public static (string Text, IReadOnlyList<string> Values) Protect(string text)
    {
        var values = new List<string>();
        string Token(string value)
        {
            values.Add(value);
            return $"[#{values.Count}]";
        }

        // A literal "[#1]" typed by a user is not a placeholder; the hidden marker splits the text so the rules can't
        // match across it.
        var segments = text.Replace("[#", "[ #", StringComparison.Ordinal).Split(Hidden);
        var result = new System.Text.StringBuilder(text.Length + 16);
        for (var i = 0; i < segments.Length; i++)
        {
            if (i > 0) result.Append(Token(Hidden));
            var segment = Email().Replace(segments[i], m => Token(m.Value));
            segment = Link().Replace(segment, m => IsOwnDomain(m.Value) ? m.Value : Token(m.Value));
            segment = PhoneCandidate().Replace(segment, m =>
                m.Value.Count(char.IsAsciiDigit) >= 9 && !IsoDates().IsMatch(m.Value.Trim()) ? Token(m.Value) : m.Value);
            result.Append(segment);
        }
        return (result.ToString(), values);
    }

    /// <summary>Puts the values <see cref="Protect"/> took out back into the translated text; any the model dropped are appended.</summary>
    public static string Restore(string translated, IReadOnlyList<string> values)
    {
        var used = new bool[values.Count];
        var restored = Placeholder().Replace(translated, m =>
        {
            var i = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) - 1;
            if (i < 0 || i >= values.Count) return string.Empty;
            used[i] = true;
            return values[i];
        });
        var missing = values.Where((_, i) => !used[i]).ToList();
        return missing.Count == 0 ? restored : $"{restored.TrimEnd()} {string.Join(' ', missing)}";
    }

    private static bool IsOwnDomain(string url) => url.Contains("staysphere", StringComparison.OrdinalIgnoreCase);

    /// <summary>What each side of the conversation is told about a screened message.</summary>
    public static string? NoticeFor(MessageSafety safety, bool viewerIsSender)
    {
        if (safety.HasFlag(MessageSafety.OffPlatformPayment))
            return viewerIsSender
                ? "Payments must go through StaySphere. Messages asking for payment elsewhere are reviewed by our trust team."
                : "Be careful: this message mentions paying outside StaySphere. Off-platform payments aren't protected — never pay by bank transfer, gift cards or crypto, and report anyone who asks.";
        if (safety.HasFlag(MessageSafety.ContactMasked))
            return viewerIsSender
                ? "Contact details were hidden. You can share them once a booking is confirmed."
                : "Contact details were hidden until a booking is confirmed.";
        return null;
    }
}

/// <summary>
/// 64-bit difference hash ("dHash") of a photo: each bit says whether a cell of a 9×8 grayscale thumbnail is brighter
/// than its right-hand neighbour. Re-encoding, resizing and mild colour edits barely change it, so a listing photo
/// copied from another listing lands within a few bits of the original.
/// </summary>
public static class PhotoFingerprint
{
    public const int Width = 9;
    public const int Height = 8;

    /// <summary>Hashes at or below this Hamming distance are treated as the same photo.</summary>
    public const int MatchDistance = 6;

    /// <summary>Hashes are compared in four 16-bit bands; two photos within 3 bits always share at least one band.</summary>
    public static readonly long[] BandMasks = [0xFFFF, 0xFFFF_0000, 0xFFFF_0000_0000, unchecked((long)0xFFFF_0000_0000_0000)];

    /// <param name="gray">Row-major 9×8 grid of average brightness values.</param>
    public static long Compute(IReadOnlyList<double> gray)
    {
        if (gray.Count != Width * Height) throw new ArgumentException($"Expected {Width * Height} values.", nameof(gray));
        ulong hash = 0;
        var bit = 0;
        for (var y = 0; y < Height; y++)
            for (var x = 0; x < Width - 1; x++, bit++)
                if (gray[y * Width + x] > gray[y * Width + x + 1]) hash |= 1UL << bit;
        return unchecked((long)hash);
    }

    public static int Distance(long a, long b) => BitOperations.PopCount(unchecked((ulong)(a ^ b)));

    /// <summary>Near-uniform images (blank walls, solid colours, placeholder graphics) hash to almost all 0s or 1s and would match each other.</summary>
    public static bool IsDistinctive(long hash)
    {
        var ones = BitOperations.PopCount(unchecked((ulong)hash));
        return ones is >= 8 and <= 56;
    }
}
