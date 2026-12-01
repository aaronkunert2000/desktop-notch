using System.Diagnostics;
using System.IO;
using System.Net.Mail;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Notch.Models;
using Notch.Views;

namespace Notch.Services;

/// <summary>
/// Datei auf das Notch ziehen → Panel mit zwei Optionen: "Worum geht es?" (Claude analysiert, Antwort im Panel,
/// Button "In Claude fortsetzen") oder "E-Mail senden" (Claude entwirft Betreff/Text, Empfänger mit Autofill, Senden per Gmail-SMTP).
/// Erkennung: Während die linke Maustaste gedrückt ist und der Zeiger oben mittig steht, erscheint das Drop-Panel.
/// </summary>
public sealed class DropMailController : IDisposable
{
    private static readonly TimeSpan HintDelay = TimeSpan.FromMilliseconds(80);
    private static readonly TimeSpan HintLinger = TimeSpan.FromMilliseconds(450);
    private const double ZoneHalfWidth = 230;      // DIP
    private const double ZoneHeight = 55;
    private const double ZoneHeightOpen = 110;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize, flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public RECT rcCaret;
    }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO info);

    private const int VK_LBUTTON = 0x01;
    private const int GUI_INMOVESIZE = 0x2;

    private readonly AppConfig _config;
    private readonly EventResolver _resolver;
    private readonly Dispatcher _dispatcher;
    private readonly ClaudeClient _claude;
    private readonly RecipientHistory _history = new();

    private DispatcherTimer? _timer;
    private DropPanelWindow? _panel;
    private CancellationTokenSource? _cts;
    private DateTime? _enterSince;
    private DateTime? _upSince;
    private string? _file;
    private string _answer = "";

    private readonly System.Windows.Window _island;

    /// <param name="island">Das Insel-Fenster; wird ausgeblendet, solange das Drop-Panel (an derselben Stelle) offen ist.</param>
    public DropMailController(AppConfig config, EventResolver resolver, Dispatcher dispatcher, System.Windows.Window island)
    {
        _config = config;
        _resolver = resolver;
        _dispatcher = dispatcher;
        _island = island;
        _claude = new ClaudeClient(config.ClaudeModel);
    }

    public void Start()
    {
        CleanupStagingRoot();   // Reste eines Absturzes
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Normal, OnTick, _dispatcher);
        Log.Info("Drop-Mail aktiv");
    }

    // ---- Erkennung -------------------------------------------------------------

    private void OnTick(object? sender, EventArgs e)
    {
        if (_panel is { Mode: not (PanelMode.Armed or PanelMode.Hint) }) return;   // Nutzer arbeitet im Panel

        // Zone zuerst: Tastenstatus nur abfragen, wenn der Cursor oben mittig steht (kein Dauer-Polling, vermeidet Keylogger-Heuristik)
        var inZone = CursorInZone() && (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 && !InMoveSize();
        var now = DateTime.UtcNow;

        if (inZone)
        {
            _upSince = null;
            _enterSince ??= now;
            // Erst nur unsichtbar "scharf schalten"; sichtbar wird das Panel erst bei einem echten Datei-Drag
            if (_panel is null && now - _enterSince >= HintDelay) OpenPanel();
            return;
        }

        _enterSince = null;
        if (_panel is null) return;

        // Kein Datei-Drag angekommen (normaler Klick oben): Fänger sofort weg, damit er keine Klicks schluckt
        if (_panel.Mode == PanelMode.Armed)
        {
            ClosePanel();
            return;
        }

        _upSince ??= now;
        // Kurze Karenz: der Drop wird erst kurz nach dem Loslassen zugestellt
        if (now - _upSince > HintLinger) ClosePanel();
    }

    private bool CursorInZone()
    {
        if (!GetCursorPos(out var p)) return false;
        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        var scale = screen.Width / System.Windows.SystemParameters.PrimaryScreenWidth;
        var center = screen.Left + screen.Width / 2.0;
        var height = (_panel is null ? ZoneHeight : ZoneHeightOpen) * scale;
        return Math.Abs(p.X - center) <= ZoneHalfWidth * scale && p.Y >= screen.Top && p.Y <= screen.Top + height;
    }

    /// <summary>Wird gerade ein Fenster verschoben/skaliert? Dann ist es kein Datei-Drag.</summary>
    private static bool InMoveSize()
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        return GetGUIThreadInfo(0, ref info) && (info.flags & GUI_INMOVESIZE) != 0;
    }

    // ---- Panel -----------------------------------------------------------------

    private void OpenPanel()
    {
        var panel = _panel = new DropPanelWindow(_history);
        panel.FileDropped += OnFileDropped;
        panel.AnalyzeRequested += OnAnalyze;
        panel.MailRequested += OnMail;
        panel.ContinueRequested += OnContinue;
        panel.RedraftRequested += OnRedraft;
        panel.SendRequested += OnSend;
        panel.CloseRequested += ClosePanel;
        panel.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_panel, panel)) return;
            _panel = null;
            SetIslandVisible(true);
        };
        // Erst bei echtem Datei-Drag: Panel ersetzt die Insel an exakt derselben Stelle
        panel.DragArrived += () => SetIslandVisible(false);
        panel.Show();
    }

    private void ClosePanel()
    {
        _cts?.Cancel();
        _cts = null;
        _upSince = _enterSince = null;
        var panel = _panel;
        _panel = null;
        SetIslandVisible(true);
        try
        {
            if (panel?.Mode == PanelMode.Armed) panel.Close();   // war nie sichtbar
            else panel?.CloseAnimated();
        }
        catch
        {
            // bereits geschlossen
        }
        CleanupStaging();
    }

    // ---- Staging: Kopie der Datei, das Original bleibt unberührt ---------------

    private static readonly string StagingRoot = Path.Combine(Log.Dir, "drop");
    private string? _stagingDir;

    private static string CopyWithProgress(string source, string dir, IProgress<double> progress, CancellationToken ct)
    {
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, Path.GetFileName(source));
        const int chunk = 1 << 20;
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, chunk);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, chunk);

        var total = Math.Max(1, input.Length);
        var buffer = new byte[chunk];
        long done = 0;
        var reported = 0.0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            output.Write(buffer, 0, read);
            done += read;
            var p = (double)done / total;
            if (p - reported >= 0.02)
            {
                progress.Report(p * 0.95);   // die letzten 5 % kommen mit dem Abschluss
                reported = p;
            }
        }
        return target;
    }

    private void CleanupStaging()
    {
        var dir = _stagingDir;
        _stagingDir = null;
        if (dir is null) return;
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
        catch (Exception ex) { Log.Error("Staging-Ordner nicht löschbar", ex); }
    }

    private static void CleanupStagingRoot()
    {
        try { if (Directory.Exists(StagingRoot)) Directory.Delete(StagingRoot, recursive: true); }
        catch (Exception ex) { Log.Error("Alte Drop-Dateien nicht löschbar", ex); }
    }

    private void SetIslandVisible(bool visible)
    {
        _island.Opacity = visible ? 1 : 0;
        _island.IsHitTestVisible = visible;
    }

    private CancellationToken NewToken()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    // ---- Ablauf ----------------------------------------------------------------

    /// <summary>Datei ins Notch übernehmen: Kopie in den Staging-Ordner, grüner Balken zeigt den Fortschritt.</summary>
    private async void OnFileDropped(string path)
    {
        var panel = _panel;
        if (panel is null) return;
        if (Directory.Exists(path)) { panel.ShowAnswer("Ordner werden nicht unterstützt, bitte eine Datei ablegen.", true); return; }
        if (!File.Exists(path)) return;

        var name = Path.GetFileName(path);
        var size = new FileInfo(path).Length;
        var dir = _stagingDir = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N")[..8]);
        var ct = NewToken();
        panel.ShowLoading(name, size);

        try
        {
            var started = DateTime.UtcNow;
            var progress = new Progress<double>(p => panel.SetProgress(p, 250));
            var staged = await Task.Run(() => CopyWithProgress(path, dir, progress, ct), ct);

            // Auch kleine Dateien sollen sichtbar "einlaufen"
            panel.SetProgress(1, 450);
            var rest = 900 - (DateTime.UtcNow - started).TotalMilliseconds;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(500, rest)), ct);

            if (!ReferenceEquals(_panel, panel)) return;
            _file = staged;
            panel.ShowChoose(name, size);
        }
        catch (OperationCanceledException)
        {
            // Panel geschlossen
        }
        catch (Exception ex)
        {
            Log.Error("Datei konnte nicht übernommen werden", ex);
            if (ReferenceEquals(_panel, panel)) panel.ShowAnswer("Datei nicht lesbar: " + ex.Message, true);
        }
    }

    private async void OnAnalyze()
    {
        var panel = _panel;
        var file = _file;
        if (panel is null || file is null) return;

        var ct = NewToken();
        panel.ShowBusy("Claude liest die Datei …");
        try
        {
            var name = Path.GetFileName(file);
            var answer = await Task.Run(() => _claude.AnalyzeAsync(FileAnalyzer.Build(file), name, ct), ct);
            if (!ReferenceEquals(_panel, panel)) return;
            _answer = answer;
            panel.ShowAnswer(answer, false);
        }
        catch (OperationCanceledException)
        {
            // Panel geschlossen
        }
        catch (Exception ex)
        {
            Log.Error("Analyse fehlgeschlagen", ex);
            if (ReferenceEquals(_panel, panel)) panel.ShowAnswer(ex.Message, true);
        }
    }

    /// <summary>Leeres Formular, kein Claude-Aufruf (spart Tokens); Claude nur auf Knopfdruck ("Entwurf").</summary>
    private void OnMail()
    {
        var panel = _panel;
        var file = _file;
        if (panel is null || file is null) return;

        panel.ShowMail(Path.GetFileName(file), new FileInfo(file).Length);
    }

    private async void OnRedraft(string instruction)
    {
        var panel = _panel;
        var file = _file;
        if (panel is null || file is null) return;

        var ct = NewToken();
        try
        {
            var name = Path.GetFileName(file);
            var draft = await Task.Run(() => _claude.DraftMailAsync(FileAnalyzer.Build(file), name, instruction, ct), ct);
            if (ReferenceEquals(_panel, panel)) panel.ApplyDraft(draft);
        }
        catch (OperationCanceledException)
        {
            // Panel geschlossen
        }
        catch (Exception ex)
        {
            Log.Error("Neuer Entwurf fehlgeschlagen", ex);
            if (ReferenceEquals(_panel, panel))
            {
                panel.SetMailBusy(false);
                panel.SetMailHint("Entwurf fehlgeschlagen: " + ex.Message);
            }
        }
    }

    private async void OnSend(DropPanelWindow.MailInput mail)
    {
        var panel = _panel;
        var file = _file;
        if (panel is null || file is null) return;

        var recipients = mail.To.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (recipients.Length == 0 || recipients.Any(a => !IsAddress(a)))
        {
            panel.SetMailHint("Empfänger fehlt oder ist keine gültige E-Mail-Adresse.");
            return;
        }

        var limit = _config.MaxAttachmentMb * 1024L * 1024L;
        var size = new FileInfo(file).Length;
        if (size > limit)
        {
            panel.SetMailHint($"Datei zu groß ({size / 1048576.0:0.#} MB). Gmail erlaubt ca. {_config.MaxAttachmentMb} MB pro Anhang.");
            return;
        }

        var subject = string.IsNullOrWhiteSpace(mail.Subject) ? Path.GetFileName(file) : mail.Subject;
        var to = string.Join(", ", recipients);
        panel.ShowSending(Path.GetFileName(file), to);

        // Progress<T> meldet auf dem UI-Thread zurück: der grüne Balken zeigt den echten Upload
        var progress = new Progress<double>(p => panel.SetProgress(p));
        try
        {
            await Task.Run(() => SmtpMailSender.SendAsync(recipients, subject, mail.Body, file, progress));
            foreach (var a in recipients) _history.Add(a);
            if (!ReferenceEquals(_panel, panel)) return;

            panel.ShowSent(to);
            await Task.Delay(1600);
            if (ReferenceEquals(_panel, panel)) ClosePanel();
        }
        catch (Exception ex)
        {
            Log.Error("Mailversand fehlgeschlagen", ex);
            if (ReferenceEquals(_panel, panel)) panel.ReturnToMail("Senden fehlgeschlagen: " + ex.Message);
        }
    }

    private void OnContinue()
    {
        if (_file is null) return;

        var prompt = $"Ich habe die Datei \"{Path.GetFileName(_file)}\" (liegt lokal bei mir, hier nicht angehängt). " +
                     $"Kurzanalyse:\n\n{_answer}\n\nBitte vertiefe das. Meine Frage: ";
        if (prompt.Length > 1800) prompt = prompt[..1800];

        try
        {
            Process.Start(new ProcessStartInfo("https://claude.ai/new?q=" + Uri.EscapeDataString(prompt)) { UseShellExecute = true });
            ClosePanel();
        }
        catch (Exception ex)
        {
            Log.Error("claude.ai konnte nicht geöffnet werden", ex);
        }
    }

    private static bool IsAddress(string s) => MailAddress.TryCreate(s, out var a) && a.Address == s;

    public void Dispose()
    {
        _timer?.Stop();
        ClosePanel();
    }
}
