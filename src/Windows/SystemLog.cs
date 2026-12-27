using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security;
using System.Xml;
using System.Xml.Linq;

namespace StandbyLens;

internal static class SystemLog
{
    internal const int MaxRecords = 4096;

    // One select per provider keeps each XPath below the Windows expression limit.
    internal static string Query(TimeWindow window)
    {
        static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        string dates = $"TimeCreated[@SystemTime >= '{Utc(window.Start - TimeWindow.Margin)}' and @SystemTime < '{Utc(window.End + TimeWindow.Margin)}']";
        var query = new XElement("Query", new XAttribute("Id", 0), new XAttribute("Path", "System"));
        foreach (var group in Signature.All.GroupBy(s => s.Provider))
        {
            var ids = string.Join(" or ", group.Select(s => "EventID=" + s.Id));
            query.Add(new XElement("Select", new XAttribute("Path", "System"),
                $"*[System[Provider[@Name='{group.Key}'] and ({ids}) and {dates}]]"));
        }
        return new XElement("QueryList", query).ToString(SaveOptions.DisableFormatting);
    }

    public static async Task<LogRead> ReadAsync(TimeWindow window, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows())
            return LogRead.Empty(ReadState.Unsupported, "Windows System events require Windows 10 or 11.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var limit = timeout.Token;
        try
        {
            return await ReadInBackground(window, limit).WaitAsync(limit);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return LogRead.Empty(ReadState.Timeout, "The System log took longer than 15 seconds. Try a shorter window.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static Task<LogRead> ReadInBackground(TimeWindow window, CancellationToken token) =>
        Task.Run(() => ReadLocal(window, token), token);

    [SupportedOSPlatform("windows")]
    internal static LogRead ReadLocal(TimeWindow window, CancellationToken token)
    {
        var events = new List<Evidence>();
        DateTimeOffset? oldest = null;
        int skipped = 0;
        try
        {
            using (var first = new EventLogReader(new EventLogQuery("System", PathType.LogName, "*")))
            using (var entry = first.ReadEvent())
            {
                if (entry?.TimeCreated is { } date) oldest = new DateTimeOffset(date).ToUniversalTime();
            }
            var query = new EventLogQuery("System", PathType.LogName, Query(window))
            {
                ReverseDirection = true, TolerateQueryErrors = false
            };
            using var reader = new EventLogReader(query);
            while (true)
            {
                token.ThrowIfCancellationRequested();
                using var record = reader.ReadEvent();
                if (record == null) break;
                if (events.Count + skipped >= MaxRecords)
                    return new(events, ReadState.Partial, "Reached 4,096 records including context. Try a shorter window.", oldest);
                try
                {
                    if (EventParser.Parse(record.ToXml()) is { } e) events.Add(e);
                    else skipped++;
                }
                catch (Exception ex) when (ex is XmlException or EventLogException or FormatException)
                {
                    skipped++;
                }
            }
            var limits = new List<string>();
            if (oldest == null) limits.Add("No retained System log start could be verified.");
            else if (oldest > window.Start) limits.Add("The oldest retained System record is later than your start.");
            if (skipped > 0) limits.Add($"Skipped {skipped} unreadable or unexpected records.");
            if (limits.Count > 0) return new(events, ReadState.Partial, string.Join(' ', limits), oldest);
            return new(events, ReadState.Ready, "Read selected System events. Retention and provider coverage can vary.", oldest);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException)
        {
            return LogRead.Empty(ReadState.Denied, "Your account cannot read the System log. No elevation was requested.");
        }
        catch (EventLogNotFoundException)
        {
            return LogRead.Empty(ReadState.Unsupported, "The Windows System channel is unavailable.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new(events, events.Count == 0 ? ReadState.Failed : ReadState.Partial,
                $"Could not finish reading the System log (0x{ex.HResult:X8}). Try again or check Event Viewer.", oldest);
        }
    }
}
