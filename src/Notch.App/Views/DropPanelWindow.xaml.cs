using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Notch.Services;

namespace Notch.Views;

public enum PanelMode { Armed, Hint, Loading, Choose, Busy, Answer, Mail, Sending, Sent }

/// <summary>
/// Das Drop-Panel ist selbst ein Notch-Zustand: Es sitzt exakt auf der Insel (die währenddessen ausgeblendet wird),
/// wächst mit derselben Federanimation aus der Pill heraus und schrumpft wieder zur Pill, sobald man das
/// Schreibfeld verlässt (Hover holt es zurück). Die Logik liegt im <see cref="DropMailController"/>.
/// </summary>
public partial class DropPanelWindow : Window
{
    public sealed record MailInput(string To, string Subject, string Body);

    private const double CompactW = 200, CompactH = 36, CompactR = 18;

    public static readonly DependencyProperty PanelRadiusProperty = DependencyProperty.Register(
        nameof(PanelRadius), typeof(double), typeof(DropPanelWindow),
        new PropertyMetadata(CompactR, (d, e) => ((DropPanelWindow)d).Panel.CornerRadius = new CornerRadius((double)e.NewValue)));

    private readonly RecipientHistory _history;
    private bool _suppressSuggest;
    private bool _compact;
    private bool _closing;
    private int _percent;
    private string _sendInfo = "";

    public double PanelRadius
    {
        get => (double)GetValue(PanelRadiusProperty);
        set => SetValue(PanelRadiusProperty, value);
    }

    public DropPanelWindow(RecipientHistory history)
    {
        InitializeComponent();
        _history = history;

        Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
        Top = 0;

        Deactivated += (_, _) =>
        {
            // Aus dem Schreibfeld getabbt: zur Pill einklappen, Eingaben bleiben erhalten
            if (Mode is PanelMode.Mail or PanelMode.Sending && !_closing)
            {
                _compact = true;
                Refresh();
            }
        };

        // Start unsichtbar: nur der Fänger reagiert, die Insel bleibt sichtbar
        Header("", "Datei hier ablegen", "Analysieren oder per E-Mail senden");
        ApplyVisibility();
    }

    public PanelMode Mode { get; private set; } = PanelMode.Armed;

    /// <summary>Echter Datei-Drag ist über dem Notch angekommen: Panel wird sichtbar, Insel soll ausblenden.</summary>
    public event Action? DragArrived;
    public event Action<string>? FileDropped;
    public event Action? AnalyzeRequested;
    public event Action? MailRequested;
    public event Action? ContinueRequested;
    public event Action? CloseRequested;
    public event Action<string>? RedraftRequested;
    public event Action<MailInput>? SendRequested;

    // ---- Zustände --------------------------------------------------------------

    public void ShowHint(bool first = false)
    {
        Mode = PanelMode.Hint;
        _compact = false;
        Header("", "Datei hier ablegen", "Analysieren oder per E-Mail senden");
        if (!first) Refresh();
        else ApplyVisibility();
    }

    /// <summary>Datei wird ins Notch übernommen (Kopie in den Staging-Ordner), grüner Balken füllt sich.</summary>
    public void ShowLoading(string fileName, long bytes)
    {
        Mode = PanelMode.Loading;
        _compact = false;
        ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ProgressScale.ScaleX = 0;
        Header("", fileName, $"{Size(bytes)} · wird geladen …");
        Refresh();
    }

    public void ShowChoose(string fileName, long bytes)
    {
        Mode = PanelMode.Choose;
        _compact = false;
        Header("", fileName, $"{Size(bytes)} · Was soll passieren?");
        Refresh();
    }

    public void ShowBusy(string text)
    {
        Mode = PanelMode.Busy;
        _compact = false;
        BusyText.Text = text;
        Header("", "Claude arbeitet", "");
        Refresh();
    }

    public void ShowAnswer(string text, bool isError)
    {
        Mode = PanelMode.Answer;
        _compact = false;
        AnswerText.Text = text;
        AnswerText.Foreground = isError ? Brush("AccentRedBrush") : Brush("TextPrimaryBrush");
        ContinueButton.Visibility = isError ? Visibility.Collapsed : Visibility.Visible;
        Header(isError ? "" : "", isError ? "Fehlgeschlagen" : "Worum es geht", "",
            isError ? "AccentRedBrush" : "AccentBlueBrush");
        Refresh();
    }

    /// <summary>Leeres E-Mail-Formular (nichts vorausgefüllt, kein Claude-Aufruf).</summary>
    public void ShowMail(string fileName, long bytes)
    {
        Mode = PanelMode.Mail;
        _compact = false;
        SubjectBox.Text = BodyBox.Text = ToBox.Text = InstructionBox.Text = "";
        AttachText.Text = $"Anhang: {fileName} ({Size(bytes)})";
        SetMailHint("");
        SendButton.IsEnabled = RedraftButton.IsEnabled = true;
        Header("", "E-Mail", "", "AccentBlueBrush");
        Refresh();

        // Tippen braucht Fokus: nur hier wird das Fenster aktiv
        Activate();
        ToBox.Focus();
    }

    /// <summary>Zurück zum Formular (z. B. nach Sendefehler), Eingaben bleiben.</summary>
    public void ReturnToMail(string hint)
    {
        Mode = PanelMode.Mail;
        _compact = false;
        ProgressTrack.Visibility = Visibility.Collapsed;
        SetMailHint(hint);
        SendButton.IsEnabled = RedraftButton.IsEnabled = true;
        Header("", "E-Mail", "", "AccentBlueBrush");
        Refresh();
    }

    public void ShowSending(string fileName, string recipients)
    {
        Mode = PanelMode.Sending;
        _percent = 0;
        _sendInfo = $"{fileName} → {recipients}";
        ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        ProgressScale.ScaleX = 0;
        UpdateSendingTexts();
        Refresh();
    }

    public void ShowSent(string recipients)
    {
        Mode = PanelMode.Sent;
        _compact = false;
        SetProgress(1);
        Header("", "Gesendet", recipients, "AccentGreenBrush");
        Refresh();
    }

    /// <summary>Echter Übertragungsfortschritt (0..1); der grüne Balken läuft weich nach.</summary>
    public void SetProgress(double p, int ms = 160)
    {
        p = Math.Clamp(p, 0, 1);
        ProgressScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(p, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        _percent = (int)Math.Round(p * 100);
        if (Mode == PanelMode.Sending) UpdateSendingTexts();
    }

    public void SetMailHint(string text)
    {
        HintText.Text = text;
        HintText.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        if (Mode == PanelMode.Mail) Relayout(150);
    }

    public void SetMailBusy(bool busy)
    {
        SendButton.IsEnabled = RedraftButton.IsEnabled = !busy;
    }

    public void ApplyDraft(MailDraft draft)
    {
        if (!string.IsNullOrWhiteSpace(draft.Subject)) SubjectBox.Text = draft.Subject;
        BodyBox.Text = draft.Body;
        SetMailHint(string.IsNullOrWhiteSpace(draft.Question) ? "" : "Claude fragt: " + draft.Question);
        SetMailBusy(false);
    }

    private void UpdateSendingTexts()
    {
        Header("", _compact ? $"Sendet {_percent} %" : "Sendet …", _compact ? "" : $"{_sendInfo} · {_percent} %",
            "AccentBlueBrush");
    }

    // ---- Darstellung -----------------------------------------------------------

    private void Header(string glyph, string title, string sub, string accent = "AccentBlueBrush")
    {
        GlyphText.Text = glyph;
        GlyphText.Foreground = Brush(accent);
        TitleText.Text = title;
        SubText.Text = sub;
    }

    private Brush Brush(string key) => (Brush)FindResource(key);

    private void ApplyVisibility()
    {
        var full = !_compact;
        ChoosePanel.Visibility = Vis(full && Mode == PanelMode.Choose);
        BusyText.Visibility = Vis(full && Mode == PanelMode.Busy);
        AnswerPanel.Visibility = Vis(full && Mode == PanelMode.Answer);
        MailPanel.Visibility = Vis(full && Mode == PanelMode.Mail);
        SubText.Visibility = Vis(full && !string.IsNullOrEmpty(SubText.Text));
        CloseButton.Visibility = Vis(full);
        ProgressTrack.Visibility = Vis(Mode is PanelMode.Loading or PanelMode.Sending or PanelMode.Sent);
        DropCatcher.Visibility = Vis(Mode is PanelMode.Armed or PanelMode.Hint);   // danach keine Klicks schlucken
        ProgressTrack.Margin = _compact ? new Thickness(16, 0, 16, 5) : new Thickness(20, 0, 20, 12);

        Body.Margin = _compact ? new Thickness(14, 0, 14, 0) : new Thickness(20, 12, 20, 16);
        HeaderGrid.Height = _compact ? CompactH : 40;

        // Titel der Pill je nach Zustand
        if (_compact)
        {
            if (Mode == PanelMode.Mail) TitleText.Text = "E-Mail · Entwurf";
            if (Mode == PanelMode.Sending) TitleText.Text = $"Sendet {_percent} %";
        }
        else if (Mode == PanelMode.Mail)
        {
            TitleText.Text = "E-Mail";
        }
        else if (Mode == PanelMode.Sending)
        {
            TitleText.Text = "Sendet …";
            SubText.Text = $"{_sendInfo} · {_percent} %";
            SubText.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Sichtbarkeit setzen, Inhalt einblenden und auf die neue Größe morphen.</summary>
    private void Refresh()
    {
        ApplyVisibility();
        Body.BeginAnimation(OpacityProperty, null);
        Body.Opacity = 0;
        Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            BeginTime = TimeSpan.FromMilliseconds(100),
            EasingFunction = (IEasingFunction)FindResource("EaseOut"),
        });
        Relayout();
    }

    /// <summary>Panel auf die Größe des Inhalts bringen (oder auf Pill-Größe, wenn eingeklappt).</summary>
    private void Relayout(int ms = 350)
    {
        if (!IsLoaded) return;

        double w, h, r;
        if (_compact)
        {
            (w, h, r) = (CompactW, CompactH, CompactR);
        }
        else
        {
            w = Mode == PanelMode.Mail ? 440 : 400;
            Body.Measure(new Size(w, double.PositiveInfinity));
            h = Body.DesiredSize.Height;
            if (Mode is PanelMode.Hint or PanelMode.Loading or PanelMode.Sending or PanelMode.Sent) h = Math.Max(h, 88);
            r = Math.Min(30, h / 2);
        }

        var spring = (IEasingFunction)FindResource("EaseSpring");
        var d = TimeSpan.FromMilliseconds(ms);
        Panel.BeginAnimation(WidthProperty, new DoubleAnimation(w, d) { EasingFunction = spring });
        Panel.BeginAnimation(HeightProperty, new DoubleAnimation(h, d) { EasingFunction = spring });
        BeginAnimation(PanelRadiusProperty, new DoubleAnimation(r, d) { EasingFunction = spring });
    }

    private static Visibility Vis(bool v) => v ? Visibility.Visible : Visibility.Collapsed;

    private static string Size(long bytes) =>
        bytes >= 1048576 ? $"{bytes / 1048576.0:0.#} MB" : $"{Math.Max(1, bytes / 1024.0):0} KB";

    /// <summary>Zur dünnen Idle-Pill einschrumpfen, ausblenden, dann schließen (wie das Notch beim Einklappen).</summary>
    public void CloseAnimated()
    {
        if (_closing) return;
        _closing = true;

        var d = TimeSpan.FromMilliseconds(250);
        var fade = new DoubleAnimation(0, d);
        fade.Completed += (_, _) => { try { Close(); } catch { /* schon zu */ } };
        Body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(120)));
        Panel.BeginAnimation(WidthProperty, new DoubleAnimation(90, d));
        Panel.BeginAnimation(HeightProperty, new DoubleAnimation(8, d));
        BeginAnimation(PanelRadiusProperty, new DoubleAnimation(4, d));
        Panel.BeginAnimation(OpacityProperty, fade);
    }

    private void OnPanelEnter(object sender, MouseEventArgs e)
    {
        if (!_compact || _closing) return;
        _compact = false;
        if (Mode == PanelMode.Sending) UpdateSendingTexts();
        Refresh();
        if (Mode == PanelMode.Mail)
        {
            Activate();
            ToBox.Focus();
        }
    }

    // ---- Drag & Drop -----------------------------------------------------------

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        var accept = Mode is PanelMode.Armed or PanelMode.Hint && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = accept ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        if (!accept) return;

        if (Mode == PanelMode.Armed) Reveal();
        Panel.BorderBrush = Brush("AccentBlueBrush");
    }

    /// <summary>Aus der Pill heraus aufklappen, genau an der Stelle der Insel.</summary>
    private void Reveal()
    {
        Mode = PanelMode.Hint;
        Panel.BeginAnimation(WidthProperty, null);
        Panel.BeginAnimation(HeightProperty, null);
        Panel.Width = CompactW;
        Panel.Height = CompactH;
        PanelRadius = CompactR;
        Panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        DragArrived?.Invoke();
        Refresh();
    }

    private void OnDragLeave(object sender, DragEventArgs e) => Panel.BorderBrush = Brushes.Transparent;

    private void OnDrop(object sender, DragEventArgs e)
    {
        Panel.BorderBrush = Brushes.Transparent;
        if (Mode is not (PanelMode.Armed or PanelMode.Hint)) return;
        if (Mode == PanelMode.Armed) Reveal();
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            FileDropped?.Invoke(files[0]);
        e.Handled = true;
    }

    // ---- Buttons ---------------------------------------------------------------

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    private void OnContinueClick(object sender, RoutedEventArgs e) => ContinueRequested?.Invoke();

    private void OnChooseClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag }) return;
        if (tag == "analyze") AnalyzeRequested?.Invoke();
        else MailRequested?.Invoke();
    }

    private void OnRedraftClick(object sender, RoutedEventArgs e)
    {
        SetMailBusy(true);
        SetMailHint("Claude schreibt …");
        RedraftRequested?.Invoke(InstructionBox.Text);
    }

    private void OnSendClick(object sender, RoutedEventArgs e) =>
        SendRequested?.Invoke(new MailInput(ToBox.Text.Trim(), SubjectBox.Text.Trim(), BodyBox.Text));

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && !SuggestBox.IsVisible)
        {
            CloseRequested?.Invoke();
            e.Handled = true;
        }
        base.OnPreviewKeyDown(e);
    }

    // ---- Autofill für "An" -----------------------------------------------------

    /// <summary>Aktuelles Teilstück nach dem letzten Komma/Semikolon.</summary>
    private (string Head, string Token) SplitRecipients()
    {
        var text = ToBox.Text;
        var i = Math.Max(text.LastIndexOf(','), text.LastIndexOf(';'));
        return i < 0 ? ("", text.Trim()) : (text[..(i + 1)] + " ", text[(i + 1)..].Trim());
    }

    private void OnToChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressSuggest) return;
        var matches = _history.Suggest(SplitRecipients().Token);
        SuggestBox.ItemsSource = matches;
        SuggestBox.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (matches.Count > 0) SuggestBox.SelectedIndex = 0;
        Relayout(150);
    }

    private void OnToKeyDown(object sender, KeyEventArgs e)
    {
        if (!SuggestBox.IsVisible || SuggestBox.Items.Count == 0) return;

        switch (e.Key)
        {
            case Key.Down:
                SuggestBox.SelectedIndex = Math.Min(SuggestBox.SelectedIndex + 1, SuggestBox.Items.Count - 1);
                e.Handled = true;
                break;
            case Key.Up:
                SuggestBox.SelectedIndex = Math.Max(SuggestBox.SelectedIndex - 1, 0);
                e.Handled = true;
                break;
            case Key.Tab:
            case Key.Enter:
                Accept(SuggestBox.SelectedItem as string);
                SubjectBox.Focus();
                e.Handled = true;
                break;
            case Key.Escape:
                SuggestBox.Visibility = Visibility.Collapsed;
                Relayout(150);
                e.Handled = true;
                break;
        }
    }

    private void OnSuggestClick(object sender, MouseButtonEventArgs e)
    {
        // Das angeklickte Element ist erst nach dem Loslassen selektiert
        Dispatcher.BeginInvoke(new Action(() =>
        {
            Accept(SuggestBox.SelectedItem as string);
            SubjectBox.Focus();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Accept(string? address)
    {
        if (address is null) return;
        _suppressSuggest = true;
        ToBox.Text = SplitRecipients().Head + address;
        ToBox.CaretIndex = ToBox.Text.Length;
        _suppressSuggest = false;
        SuggestBox.Visibility = Visibility.Collapsed;
        Relayout(150);
    }
}
