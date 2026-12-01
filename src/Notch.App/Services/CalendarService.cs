using System.Net.Http;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Notch.Models;

namespace Notch.Services;

/// <summary>
/// Termin-Countdown: liest die private iCal-Adresse des Google-Kalenders (kein Login nötig),
/// zeigt 10 und 1 Minute vor Beginn eine kurze Meldung; Klick öffnet den Meeting-Link, falls vorhanden.
/// Läuft auf dem UI-Thread (Timer), geparst wird im Hintergrund.
/// </summary>
public sealed class CalendarService : IDisposable
{
    private const string Source = "calendar";
    private const int RefreshMinutes = 10;
    private const int HorizonHours = 36;
    private static readonly int[] RemindMinutes = { 1, 10 };   // aufsteigend

    private static readonly Regex MeetLink = new(
        @"https://(?:meet\.google\.com|[\w.-]*zoom\.us|teams\.microsoft\.com|teams\.live\.com)/[^\s<>""\\]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // IPv4 zuerst: auf Netzen ohne IPv6-Route scheitert sonst der Verbindungsaufbau
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        ConnectCallback = async (ctx, ct) =>
        {
            var addrs = await System.Net.Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
            Exception? last = null;
            foreach (var a in addrs.OrderBy(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 0 : 1))
            {
                var s = new System.Net.Sockets.Socket(a.AddressFamily, System.Net.Sockets.SocketType.Stream,
                    System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await s.ConnectAsync(new System.Net.IPEndPoint(a, ctx.DnsEndPoint.Port), ct);
                    return new System.Net.Sockets.NetworkStream(s, ownsSocket: true);
                }
                catch (Exception ex) { last = ex; s.Dispose(); }
            }
            throw last ?? new HttpRequestException("Keine Adresse für " + ctx.DnsEndPoint.Host);
        }
    }) { Timeout = TimeSpan.FromSeconds(30) };

    private sealed record Entry(string Key, string Title, string Where, DateTime Start, string? Link);

    private readonly EventResolver _resolver;
    private readonly string _url;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly HashSet<string> _announced = new();
    private List<Entry> _entries = new();
    private DateTime _lastFetch = DateTime.MinValue;
    private bool _busy;

    public CalendarService(EventResolver resolver, string icsUrl)
    {
        _resolver = resolver;
        _url = icsUrl;
        _tick.Tick += async (_, _) => await TickAsync();
    }

    public void Start()
    {
        _tick.Start();
        _ = TickAsync();
        Log.Info("Kalender-Countdown aktiv");
    }

    private async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            if ((DateTime.Now - _lastFetch).TotalMinutes >= RefreshMinutes) await RefreshAsync();
            Remind();
        }
        catch (Exception ex)
        {
            Log.Error("Kalender: Fehler im Durchlauf", ex);
        }
        finally
        {
            _busy = false;
        }
    }

    private async Task RefreshAsync()
    {
        _lastFetch = DateTime.Now;   // bei Fehler erst in RefreshMinutes erneut versuchen
        try
        {
            var ics = await Http.GetStringAsync(_url);
            _entries = await Task.Run(() => Parse(ics));
            Log.Info($"Kalender geladen: {_entries.Count} Termine in den nächsten {HorizonHours} h");
        }
        catch (Exception ex)
        {
            Log.Error($"Kalender nicht ladbar: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static List<Entry> Parse(string ics)
    {
        var result = new List<Entry>();
        var cal = Calendar.Load(ics);
        var from = DateTime.Now.AddHours(-1);
        var to = DateTime.Now.AddHours(HorizonHours);

        foreach (var occ in cal.GetOccurrences(from, to))
        {
            if (occ.Source is not CalendarEvent ev || ev.IsAllDay) continue;
            if (string.Equals(ev.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase)) continue;

            var start = occ.Period.StartTime.AsSystemLocal;
            var haystack = $"{ev.Location} {ev.Description} {ev.Url}";
            var link = MeetLink.Match(haystack) is { Success: true } m ? m.Value : null;

            var where = (ev.Location ?? "").Trim();
            if (where.StartsWith("http", StringComparison.OrdinalIgnoreCase)) where = "";
            if (where.Length > 40) where = where[..40] + "…";

            var title = string.IsNullOrWhiteSpace(ev.Summary) ? "Termin" : ev.Summary.Trim();
            result.Add(new Entry($"{ev.Uid}|{start:yyyyMMddHHmm}", title, where, start, link));
        }
        return result.OrderBy(e => e.Start).ToList();
    }

    private void Remind()
    {
        var now = DateTime.Now;
        foreach (var e in _entries)
        {
            var mins = (e.Start - now).TotalMinutes;
            if (mins <= 0) continue;

            // kleinste passende Stufe; größere Stufen gelten dann ebenfalls als erledigt
            foreach (var r in RemindMinutes)
            {
                if (mins > r) continue;
                if (_announced.Add($"{e.Key}|{r}"))
                {
                    foreach (var larger in RemindMinutes.Where(x => x > r)) _announced.Add($"{e.Key}|{larger}");
                    Announce(e, mins);
                }
                break;
            }
        }
        if (_announced.Count > 500) _announced.Clear();
    }

    private void Announce(Entry e, double mins)
    {
        var m = Math.Max(1, (int)Math.Ceiling(mins));
        var sub = $"in {m} min" + (e.Where.Length > 0 ? $" · {e.Where}" : "");
        Log.Info($"Kalender-Erinnerung: {e.Title} ({sub})");
        _resolver.Submit(new NotchEvent(Source, EventKind.Message, e.Title, sub,
            TtlSeconds: 15, Id: e.Key, Open: e.Link, Glyph: ""));
    }

    public void Dispose() => _tick.Stop();
}
