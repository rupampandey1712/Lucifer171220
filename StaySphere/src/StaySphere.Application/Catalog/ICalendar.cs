using System.Globalization;
using System.Text;

namespace StaySphere.Application.Catalog;

/// <summary>A busy period from an imported calendar, as nights: <see cref="Start"/> inclusive to <see cref="End"/> exclusive.</summary>
public sealed record CalendarEvent(DateOnly Start, DateOnly End, string? Summary);

/// <summary>The result of reading a feed. Invalid means it wasn't an iCalendar at all, and must not release any dates.</summary>
public sealed record ParsedCalendar(bool IsValid, IReadOnlyList<CalendarEvent> Events, string? Error = null);

/// <summary>
/// A deliberately small reader for the iCalendar (RFC 5545) feeds booking sites publish: all-day or timed VEVENTs with
/// DTSTART/DTEND (or DURATION in days). Cancelled and free ("TRANSPARENT") events are skipped. Recurrence rules are
/// ignored (only the first occurrence counts): booking feeds list each stay as its own event.
/// </summary>
public static class ICalendarReader
{
    public const int MaxEvents = 5000;

    public static ParsedCalendar Parse(string text)
    {
        var lines = Unfold(text);
        if (!lines.Any(l => l.Equals("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase)))
            return new ParsedCalendar(false, [], "The address didn't return an iCal calendar (no BEGIN:VCALENDAR).");

        var events = new List<CalendarEvent>();
        Dictionary<string, (string Params, string Value)>? current = null;
        foreach (var line in lines)
        {
            if (line.Equals("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase)) { current = new(StringComparer.OrdinalIgnoreCase); continue; }
            if (line.Equals("END:VEVENT", StringComparison.OrdinalIgnoreCase))
            {
                if (current is not null && ToEvent(current) is { } e) events.Add(e);
                current = null;
                if (events.Count >= MaxEvents) break;
                continue;
            }
            if (current is null) continue;
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var head = line[..colon];
            var semi = head.IndexOf(';');
            var name = semi < 0 ? head : head[..semi];
            current.TryAdd(name, (semi < 0 ? "" : head[(semi + 1)..], line[(colon + 1)..]));
        }

        return new ParsedCalendar(true, events);
    }

    private static CalendarEvent? ToEvent(Dictionary<string, (string Params, string Value)> p)
    {
        if (p.TryGetValue("STATUS", out var status) && status.Value.Trim().Equals("CANCELLED", StringComparison.OrdinalIgnoreCase)) return null;
        if (p.TryGetValue("TRANSP", out var transp) && transp.Value.Trim().Equals("TRANSPARENT", StringComparison.OrdinalIgnoreCase)) return null;
        if (!p.TryGetValue("DTSTART", out var dtStart) || ParseDate(dtStart.Value) is not { } start) return null;

        DateOnly end;
        if (p.TryGetValue("DTEND", out var dtEnd) && ParseDate(dtEnd.Value) is { } e) end = e.Date;
        else if (p.TryGetValue("DURATION", out var duration) && DurationDays(duration.Value) is { } days) end = start.Date.AddDays(days);
        else end = start.Date.AddDays(1);
        // A timed event that ends on the day it starts (or an all-day event with a bad end) still blocks that night.
        if (end <= start.Date) end = start.Date.AddDays(1);

        var summary = p.TryGetValue("SUMMARY", out var s) ? Unescape(s.Value) : null;
        return new CalendarEvent(start.Date, end, summary);
    }

    private sealed record DateValue(DateOnly Date);

    /// <summary>yyyyMMdd, yyyyMMddTHHmmss or yyyyMMddTHHmmssZ. A UTC time is converted to its UTC date.</summary>
    private static DateValue? ParseDate(string value)
    {
        value = value.Trim();
        if (value.Length < 8 || !DateOnly.TryParseExact(value[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) return null;
        return new DateValue(date);
    }

    /// <summary>Whole days of an RFC 5545 duration such as P3D or P1W (time parts round down).</summary>
    private static int? DurationDays(string value)
    {
        value = value.Trim().TrimStart('+');
        if (!value.StartsWith('P')) return null;
        var body = value[1..];
        var t = body.IndexOf('T');
        if (t >= 0) body = body[..t];
        if (body.EndsWith('W') && int.TryParse(body[..^1], CultureInfo.InvariantCulture, out var weeks)) return weeks * 7;
        if (body.EndsWith('D') && int.TryParse(body[..^1], CultureInfo.InvariantCulture, out var d)) return d;
        return t >= 0 ? 0 : null;
    }

    /// <summary>RFC 5545 line unfolding: a line starting with a space or tab continues the previous one.</summary>
    private static List<string> Unfold(string text)
    {
        var result = new List<string>();
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (raw.Length > 0 && (raw[0] == ' ' || raw[0] == '\t') && result.Count > 0) result[^1] += raw[1..];
            else if (raw.Length > 0) result.Add(raw);
        }

        return result;
    }

    private static string Unescape(string s) =>
        s.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\").Trim();
}

/// <summary>Writes the listing's feed: one all-day event per booking or blocked period. No guest names or details.</summary>
public static class ICalendarWriter
{
    public sealed record Entry(string Uid, DateOnly Start, DateOnly End, string Summary);

    public static string Write(string calendarName, IEnumerable<Entry> entries, DateTimeOffset now)
    {
        var sb = new StringBuilder();
        void Line(string line)
        {
            // Fold at 75 octets (RFC 5545 §3.1); the content here is ASCII apart from the listing title.
            var bytes = Encoding.UTF8.GetByteCount(line);
            if (bytes <= 75) { sb.Append(line).Append("\r\n"); return; }
            var first = true;
            var chunk = new StringBuilder();
            foreach (var rune in line.EnumerateRunes())
            {
                var limit = first ? 75 : 74;
                if (Encoding.UTF8.GetByteCount(chunk.ToString() + rune) > limit)
                {
                    sb.Append(first ? "" : " ").Append(chunk).Append("\r\n");
                    chunk.Clear();
                    first = false;
                }
                chunk.Append(rune.ToString());
            }
            sb.Append(first ? "" : " ").Append(chunk).Append("\r\n");
        }

        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//StaySphere//Calendar sync//EN");
        Line("CALSCALE:GREGORIAN");
        Line("METHOD:PUBLISH");
        Line($"X-WR-CALNAME:{Escape(calendarName)}");
        foreach (var e in entries)
        {
            Line("BEGIN:VEVENT");
            Line($"UID:{e.Uid}");
            Line($"DTSTAMP:{stamp}");
            Line($"DTSTART;VALUE=DATE:{e.Start:yyyyMMdd}");
            Line($"DTEND;VALUE=DATE:{e.End:yyyyMMdd}");
            Line($"SUMMARY:{Escape(e.Summary)}");
            Line("TRANSP:OPAQUE");
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return sb.ToString();
    }

    /// <summary>Groups single dates into consecutive runs: [1,2,3,7] → (1..4), (7..8).</summary>
    public static IEnumerable<(DateOnly Start, DateOnly End)> Ranges(IEnumerable<DateOnly> dates)
    {
        DateOnly? start = null, prev = null;
        foreach (var d in dates.Distinct().Order())
        {
            if (prev is { } p && d == p.AddDays(1)) { prev = d; continue; }
            if (start is { } s) yield return (s, prev!.Value.AddDays(1));
            start = prev = d;
        }
        if (start is { } last) yield return (last, prev!.Value.AddDays(1));
    }

    private static string Escape(string s) =>
        s.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r", "").Replace("\n", "\\n");
}
