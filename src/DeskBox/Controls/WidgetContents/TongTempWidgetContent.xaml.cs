using DeskBox.Services;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace DeskBox.Controls.WidgetContents;

public sealed partial class TongTempWidgetContent : UserControl, IDisposable
{
    private readonly LocalizationService _localization;
    private readonly TongTempSecretStore _secretStore;
    private DispatcherQueueTimer? _refreshTimer;
    private CancellationTokenSource? _requestCts;
    private string _acAutoDo = "auto_on";
    private bool _isWindowVisible = true;
    private bool _isCompactCollapsed;
    private bool _isRequestInFlight;
    private bool _isDisposed;
    private DateTimeOffset? _lastFetchedAt;
    private TongTempDeskPayload? _lastPayload;

    public TongTempWidgetContent(
        LocalizationService localization,
        TongTempSecretStore? secretStore = null)
    {
        InitializeComponent();
        _localization = localization;
        _secretStore = secretStore ?? TongTempSecretStore.Shared;

        ApplyLocalizedStrings();
        _secretStore.ConfigurationChanged += OnSecretConfigurationChanged;
        _localization.LanguageChanged += OnLanguageChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public Task InitializeAsync()
    {
        EnsureTimerConfigured();
        return RefreshAsync();
    }

    public void OnWindowVisibilityChanged(bool visible)
    {
        _isWindowVisible = visible;
        UpdateTimerRunningState();
        if (visible && !_isDisposed)
        {
            _ = RefreshAsync();
        }
    }

    public void OnCompactStateChanged(bool collapsed)
    {
        _isCompactCollapsed = collapsed;
        UpdateTimerRunningState();
    }

    public async Task RefreshAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        TongTempCredentialsSnapshot creds = _secretStore.GetSnapshot();
        if (!creds.IsConfigured)
        {
            ShowUnconfiguredState();
            return;
        }

        await ExecuteRequestAsync(
            ct => TongTempClient.FetchDeskAsync(creds.ServerBaseUrl, creds.ApiKey, ct),
            isAcCommand: false);
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _secretStore.ConfigurationChanged -= OnSecretConfigurationChanged;
        _localization.LanguageChanged -= OnLanguageChanged;
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;

        if (_refreshTimer is not null)
        {
            _refreshTimer.Stop();
            _refreshTimer.Tick -= RefreshTimer_Tick;
            _refreshTimer = null;
        }

        CancelPendingRequest();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        EnsureTimerConfigured();
        UpdateTimerRunningState();
        _ = RefreshAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _refreshTimer?.Stop();
    }

    private void OnLanguageChanged()
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isDisposed)
            {
                return;
            }

            ApplyLocalizedStrings();
            if (_lastPayload is not null)
            {
                RenderPayload(_lastPayload);
            }
        });
    }

    private void OnSecretConfigurationChanged()
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (_isDisposed)
            {
                return;
            }

            EnsureTimerConfigured();
            _ = RefreshAsync();
        });
    }

    private void EnsureTimerConfigured()
    {
        if (_isDisposed || DispatcherQueue is null)
        {
            return;
        }

        int intervalSec = _secretStore.GetSnapshot().RefreshIntervalSeconds;
        if (_refreshTimer is null)
        {
            _refreshTimer = DispatcherQueue.CreateTimer();
            _refreshTimer.Tick += RefreshTimer_Tick;
        }

        _refreshTimer.Interval = TimeSpan.FromSeconds(intervalSec);
        UpdateTimerRunningState();
    }

    private void UpdateTimerRunningState()
    {
        if (_refreshTimer is null || _isDisposed)
        {
            return;
        }

        bool shouldRun = IsLoaded && _isWindowVisible && !_isCompactCollapsed && _secretStore.GetSnapshot().IsConfigured;
        if (shouldRun && !_refreshTimer.IsRunning)
        {
            _refreshTimer.Start();
        }
        else if (!shouldRun && _refreshTimer.IsRunning)
        {
            _refreshTimer.Stop();
        }
    }

    private void RefreshTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (!_isRequestInFlight)
        {
            _ = RefreshAsync();
        }
    }

    private void ApplyLocalizedStrings()
    {
        SetupTitleText.Text = _localization.T("TongTemp.Setup.Title");
        SetupSubtitleText.Text = _localization.T("TongTemp.Setup.Subtitle");
        OpenSettingsButton.Content = _localization.T("TongTemp.Setup.OpenSettings");
        AcOnButton.Content = _localization.T("TongTemp.Ac.On1h");
        AcOffButton.Content = _localization.T("TongTemp.Ac.Off");
        if (string.IsNullOrWhiteSpace(_lastPayload?.AcAutoText))
        {
            AcAutoButton.Content = _localization.T("TongTemp.Ac.Auto");
        }

        ToolTipService.SetToolTip(RefreshButton, _localization.T("TongTemp.Refresh"));
        ToolTipService.SetToolTip(SettingsIconButton, _localization.T("Widget.Settings.TongTemp"));

        if (_lastPayload is null && SetupCard.Visibility != Visibility.Visible)
        {
            BannerText.Text = _localization.T("TongTemp.Loading");
        }
    }

    private void ShowUnconfiguredState()
    {
        SetupCard.Visibility = Visibility.Visible;
        ErrorCard.Visibility = Visibility.Collapsed;
        BannerCard.Visibility = Visibility.Collapsed;
        SensorListPanel.Children.Clear();
        AcCard.Visibility = Visibility.Collapsed;
        NoteText.Visibility = Visibility.Collapsed;
        FooterText.Text = _localization.T("TongTemp.Setup.Footer");
        UpdateTimerRunningState();
    }

    private async Task ExecuteRequestAsync(
        Func<CancellationToken, Task<TongTempFetchResult>> requestFunc,
        bool isAcCommand)
    {
        if (_isDisposed)
        {
            return;
        }

        CancelPendingRequest();
        var cts = new CancellationTokenSource();
        _requestCts = cts;
        _isRequestInFlight = true;
        SetInteractiveButtonsEnabled(false);

        try
        {
            TongTempFetchResult result = await requestFunc(cts.Token);
            if (_isDisposed || cts.IsCancellationRequested)
            {
                return;
            }

            switch (result.Status)
            {
                case TongTempFetchStatus.NotConfigured:
                    ShowUnconfiguredState();
                    break;

                case TongTempFetchStatus.AuthRequired:
                    SetupCard.Visibility = Visibility.Collapsed;
                    ErrorCard.Visibility = Visibility.Visible;
                    ErrorText.Text = _localization.T("TongTemp.Error.AuthRequired");
                    BannerCard.Visibility = Visibility.Visible;
                    break;

                case TongTempFetchStatus.Error:
                    SetupCard.Visibility = Visibility.Collapsed;
                    ErrorCard.Visibility = Visibility.Visible;
                    ErrorText.Text = string.Format(
                        _localization.T("TongTemp.Error.Network"),
                        result.ErrorMessage ?? "Unknown error");
                    BannerCard.Visibility = Visibility.Visible;
                    break;

                case TongTempFetchStatus.Ok when result.Payload is not null:
                    _lastFetchedAt = DateTimeOffset.Now;
                    _lastPayload = result.Payload;
                    SetupCard.Visibility = Visibility.Collapsed;
                    ErrorCard.Visibility = Visibility.Collapsed;
                    BannerCard.Visibility = Visibility.Visible;
                    RenderPayload(result.Payload);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer refresh or disposed.
        }
        finally
        {
            if (ReferenceEquals(_requestCts, cts))
            {
                _requestCts = null;
                _isRequestInFlight = false;
                SetInteractiveButtonsEnabled(true);
            }

            cts.Dispose();
        }
    }

    private void RenderPayload(TongTempDeskPayload payload)
    {
        BannerText.Text = string.IsNullOrWhiteSpace(payload.Banner)
            ? _localization.T("TongTemp.Loading")
            : payload.Banner;
        ApplyBannerTone(payload.Tone);

        SensorListPanel.Children.Clear();
        if (payload.Rows is { Count: > 0 })
        {
            foreach (TongTempSensorRow row in payload.Rows.Take(12))
            {
                SensorListPanel.Children.Add(BuildSensorRowElement(row));
            }
        }

        if (payload.ShowAc)
        {
            AcCard.Visibility = Visibility.Visible;
            AcNameText.Text = payload.AcName;
            AcStateText.Text = payload.AcState;
            AcStateText.Foreground = ResolveToneBrush(payload.AcStateTone);
            AcLineText.Text = payload.AcLine;
            AcLineText.Visibility = string.IsNullOrWhiteSpace(payload.AcLine)
                ? Visibility.Collapsed
                : Visibility.Visible;
            AcLineText.Foreground = ResolveToneBrush(payload.AcLineTone);
            AcAutoButton.Content = string.IsNullOrWhiteSpace(payload.AcAutoText)
                ? _localization.T("TongTemp.Ac.Auto")
                : payload.AcAutoText;
            _acAutoDo = string.IsNullOrWhiteSpace(payload.AcAutoDo) ? "auto_on" : payload.AcAutoDo;
        }
        else
        {
            AcCard.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(payload.Note))
        {
            NoteText.Visibility = Visibility.Visible;
            NoteText.Text = payload.Note;
            NoteText.Foreground = ResolveToneBrush(payload.NoteTone);
        }
        else
        {
            NoteText.Visibility = Visibility.Collapsed;
        }

        string fetchedTime = _lastFetchedAt?.ToString("HH:mm:ss") ?? "--:--";
        int intervalSec = _secretStore.GetSnapshot().RefreshIntervalSeconds;
        FooterText.Text = string.IsNullOrWhiteSpace(payload.Updated)
            ? $"{fetchedTime} · {intervalSec}s"
            : $"{payload.Updated} · {fetchedTime} · {intervalSec}s";
    }

    private UIElement BuildSensorRowElement(TongTempSensorRow row)
    {
        var container = new StackPanel
        {
            Spacing = 3,
            Padding = new Thickness(2, 2, 2, 2)
        };
        if (!string.IsNullOrWhiteSpace(row.Limit))
        {
            ToolTipService.SetToolTip(container, $"{row.Name} · {row.Limit}");
        }

        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var nameText = new TextBlock
        {
            Text = row.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(nameText, 0);

        var limitText = new TextBlock
        {
            Text = row.Limit,
            FontSize = 11,
            Foreground = ResolveToneBrush("muted"),
            VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(limitText, 1);

        var valueText = new TextBlock
        {
            Text = row.Temperature,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = ResolveToneBrush(row.Tone),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(valueText, 2);

        head.Children.Add(nameText);
        head.Children.Add(limitText);
        head.Children.Add(valueText);

        var bar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Value = Math.Clamp(row.Percent, 0, 100),
            Foreground = ResolveToneBrush(row.BarTone)
        };

        container.Children.Add(head);
        container.Children.Add(bar);
        return container;
    }

    private void ApplyBannerTone(string? tone)
    {
        switch ((tone ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "danger":
            case "critical":
            case "error":
                BannerCard.Background = new SolidColorBrush(Color.FromArgb(44, 220, 38, 38));
                BannerCard.BorderBrush = new SolidColorBrush(Color.FromArgb(110, 220, 38, 38));
                break;
            case "warning":
            case "caution":
                BannerCard.Background = new SolidColorBrush(Color.FromArgb(44, 217, 119, 6));
                BannerCard.BorderBrush = new SolidColorBrush(Color.FromArgb(110, 217, 119, 6));
                break;
            case "success":
            case "ok":
            case "normal":
                BannerCard.Background = new SolidColorBrush(Color.FromArgb(40, 22, 163, 74));
                BannerCard.BorderBrush = new SolidColorBrush(Color.FromArgb(100, 22, 163, 74));
                break;
            default:
                BannerCard.ClearValue(Border.BackgroundProperty);
                BannerCard.ClearValue(Border.BorderBrushProperty);
                break;
        }
    }

    private static Brush ResolveToneBrush(string? tone)
    {
        return (tone ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "danger" or "critical" or "error" or "red" => new SolidColorBrush(Color.FromArgb(255, 239, 68, 68)),
            "warning" or "caution" or "amber" or "orange" => new SolidColorBrush(Color.FromArgb(255, 245, 158, 11)),
            "success" or "ok" or "normal" or "green" => new SolidColorBrush(Color.FromArgb(255, 34, 197, 94)),
            "accent" or "info" or "blue" => new SolidColorBrush(Color.FromArgb(255, 59, 130, 246)),
            "muted" or "secondary" => new SolidColorBrush(Color.FromArgb(180, 148, 163, 184)),
            _ => new SolidColorBrush(Colors.White)
        };
    }

    private void SetInteractiveButtonsEnabled(bool enabled)
    {
        RefreshButton.IsEnabled = enabled;
        AcOnButton.IsEnabled = enabled;
        AcOffButton.IsEnabled = enabled;
        AcAutoButton.IsEnabled = enabled;
    }

    private void CancelPendingRequest()
    {
        try
        {
            _requestCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race.
        }
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshAsync();
    }

    private void OpenSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        App.Current.ShowSettings("TongTempSettings");
    }

    private void AcOnButton_Click(object sender, RoutedEventArgs e)
    {
        _ = SendAcActionAsync("on");
    }

    private void AcOffButton_Click(object sender, RoutedEventArgs e)
    {
        _ = SendAcActionAsync("off");
    }

    private void AcAutoButton_Click(object sender, RoutedEventArgs e)
    {
        _ = SendAcActionAsync(_acAutoDo);
    }

    private Task SendAcActionAsync(string action)
    {
        TongTempCredentialsSnapshot creds = _secretStore.GetSnapshot();
        if (!creds.IsConfigured)
        {
            ShowUnconfiguredState();
            return Task.CompletedTask;
        }

        return ExecuteRequestAsync(
            ct => TongTempClient.SendAcCommandAsync(creds.ServerBaseUrl, creds.ApiKey, action, ct),
            isAcCommand: true);
    }
}
