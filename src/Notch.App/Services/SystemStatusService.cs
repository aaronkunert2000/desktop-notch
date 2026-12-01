using System.Windows.Threading;
using Notch.Models;

namespace Notch.Services;

/// <summary>
/// Dezenter Systemstatus: Netzteil an/ab und Akku niedrig.
/// Nur Abfragen, keine globalen Hooks. Meldungen sind kurz (3 s).
/// </summary>
public sealed class SystemStatusService : IDisposable
{
    private const string Source = "system";

    private readonly EventResolver _resolver;
    private readonly int _lowPercent;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(30) };
    private bool? _online;
    private bool _lowShown;

    public SystemStatusService(EventResolver resolver, int lowPercent)
    {
        _resolver = resolver;
        _lowPercent = lowPercent;
        _poll.Tick += (_, _) => PollBattery();
    }

    public void Start()
    {
        PollBattery();
        _poll.Start();
        Log.Info("Systemstatus aktiv");
    }

    private void PollBattery()
    {
        try
        {
            var ps = System.Windows.Forms.SystemInformation.PowerStatus;
            if (ps.BatteryChargeStatus.HasFlag(System.Windows.Forms.BatteryChargeStatus.NoSystemBattery))
            {
                _poll.Stop();   // Desktop-PC ohne Akku
                return;
            }

            var online = ps.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
            var pct = (int)Math.Round(ps.BatteryLifePercent * 100);

            if (_online is { } before && before != online)
                Show(online ? "Netzteil verbunden" : "Akkubetrieb", $"{pct} %");
            _online = online;

            if (!online && pct <= _lowPercent && !_lowShown)
            {
                _lowShown = true;
                _resolver.Submit(new NotchEvent(Source, EventKind.Message, "Akku niedrig", $"{pct} %",
                    TtlSeconds: 6, Id: "battery-low"));
            }
            if (online || pct > _lowPercent + 5) _lowShown = false;
        }
        catch (Exception ex)
        {
            Log.Error("Systemstatus: Akku nicht lesbar", ex);
            _poll.Stop();
        }
    }

    private void Show(string title, string subtitle) =>
        _resolver.Submit(new NotchEvent(Source, EventKind.Info, title, subtitle, TtlSeconds: 3, Id: "status"));

    public void Dispose() => _poll.Stop();
}
