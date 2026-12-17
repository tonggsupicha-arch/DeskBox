using DeskBox.Contracts;
using DeskBox.Models;
using DeskBox.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DeskBox.Views.SettingsSections;

public sealed partial class TongTempSettingsSection : UserControl
{
    private SettingsService? _settingsService;
    private LocalizationService? _localization;
    private ISettingsWidgetActions? _widgetActions;
    private TongTempSecretStore _secretStore = TongTempSecretStore.Shared;
    private bool _isLoading;

    public TongTempSettingsSection()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    public event EventHandler? ResetTongTempRequested;

    public void Configure(
        SettingsService settingsService,
        LocalizationService localizationService,
        ISettingsWidgetActions widgetActions,
        TongTempSecretStore? secretStore = null)
    {
        _settingsService = settingsService;
        _localization = localizationService;
        _widgetActions = widgetActions;
        _secretStore = secretStore ?? TongTempSecretStore.Shared;
        RefreshFromSettings();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        RefreshFromSettings();
    }

    public void RefreshFromSettings()
    {
        if (_localization is not null)
        {
            PrivacyNoticeInfoBar.Title = _localization.T("Settings.TongTemp.Privacy.Title");
            PrivacyNoticeInfoBar.Message = _localization.T("Settings.TongTemp.Privacy.Message");
            SaveButton.Content = _localization.T("Settings.TongTemp.Save");
            TestConnectionButton.Content = _localization.T("Settings.TongTemp.TestConnection");
            ClearCredentialsButton.Content = _localization.T("Settings.TongTemp.ClearCredentials");
            ResetWidgetButton.Content = _localization.T("Settings.TongTemp.Reset.Button");
        }

        _isLoading = true;
        try
        {
            if (_widgetActions is not null)
            {
                EnableTongTempToggle.IsOn = _widgetActions.IsFeatureWidgetEnabled(WidgetKind.TongTemp);
            }

            TongTempCredentialsSnapshot snapshot = _secretStore.GetSnapshot();
            ServerUrlBox.Password = snapshot.ServerBaseUrl;
            ApiKeyBox.Password = snapshot.ApiKey;
            SelectRefreshInterval(snapshot.RefreshIntervalSeconds);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void SelectRefreshInterval(int seconds)
    {
        string targetTag = seconds.ToString();
        foreach (object item in RefreshIntervalComboBox.Items)
        {
            if (item is ComboBoxItem comboItem &&
                string.Equals(comboItem.Tag?.ToString(), targetTag, StringComparison.Ordinal))
            {
                RefreshIntervalComboBox.SelectedItem = comboItem;
                return;
            }
        }

        RefreshIntervalComboBox.SelectedIndex = 1; // 30s default
    }

    private int GetSelectedRefreshIntervalSeconds()
    {
        if (RefreshIntervalComboBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out int seconds))
        {
            return TongTempSecretStore.ClampRefreshInterval(seconds);
        }

        return TongTempSecretStore.DefaultRefreshIntervalSeconds;
    }

    private async void EnableTongTempToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _settingsService is null || _widgetActions is null)
        {
            return;
        }

        bool desired = EnableTongTempToggle.IsOn;
        try
        {
            _settingsService.MutateGraphUnderLock(() =>
                FeatureWidgetSettings.SetEnabled(_settingsService.Settings, WidgetKind.TongTemp, desired));
            await _settingsService.SaveAsync();
            bool applied = await _widgetActions.SetFeatureWidgetEnabled(WidgetKind.TongTemp, desired);
            if (applied != desired)
            {
                _isLoading = true;
                try
                {
                    EnableTongTempToggle.IsOn = applied;
                    _settingsService.MutateGraphUnderLock(() =>
                        FeatureWidgetSettings.SetEnabled(_settingsService.Settings, WidgetKind.TongTemp, applied));
                }
                finally
                {
                    _isLoading = false;
                }
            }
        }
        catch (Exception ex)
        {
            App.Log($"[TongTempSettings] Toggle widget failed: {ex.Message}");
            ShowStatus(InfoBarSeverity.Error, ex.Message);
        }
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        string url = ServerUrlBox.Password;
        string key = ApiKeyBox.Password;
        int interval = GetSelectedRefreshIntervalSeconds();

        if (!_secretStore.TrySave(url, key, interval, out string? error))
        {
            ShowStatus(InfoBarSeverity.Error, error ?? "Invalid settings.");
            return;
        }

        ShowStatus(
            InfoBarSeverity.Success,
            _localization?.T("Settings.TongTemp.Status.Saved") ?? "Saved encrypted credentials.");
    }

    private async void TestConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        string url = ServerUrlBox.Password;
        string key = ApiKeyBox.Password;
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(key))
        {
            ShowStatus(
                InfoBarSeverity.Warning,
                _localization?.T("Settings.TongTemp.Status.MissingFields") ?? "Enter Server URL and API Key first.");
            return;
        }

        TestConnectionButton.IsEnabled = false;
        try
        {
            TongTempFetchResult result = await TongTempClient.FetchDeskAsync(url, key);
            switch (result.Status)
            {
                case TongTempFetchStatus.Ok when result.Payload is not null:
                    string msg = string.Format(
                        _localization?.T("Settings.TongTemp.Status.TestOk") ?? "Connected ({0})",
                        string.IsNullOrWhiteSpace(result.Payload.Banner)
                            ? result.Payload.Peak
                            : result.Payload.Banner);
                    ShowStatus(InfoBarSeverity.Success, msg);
                    break;
                case TongTempFetchStatus.AuthRequired:
                    ShowStatus(
                        InfoBarSeverity.Error,
                        _localization?.T("TongTemp.Error.AuthRequired") ?? "Authentication failed.");
                    break;
                default:
                    ShowStatus(
                        InfoBarSeverity.Error,
                        result.ErrorMessage ?? "Connection failed.");
                    break;
            }
        }
        finally
        {
            TestConnectionButton.IsEnabled = true;
        }
    }

    private void ClearCredentialsButton_Click(object sender, RoutedEventArgs e)
    {
        _secretStore.Clear();
        _isLoading = true;
        try
        {
            ServerUrlBox.Password = string.Empty;
            ApiKeyBox.Password = string.Empty;
            SelectRefreshInterval(TongTempSecretStore.DefaultRefreshIntervalSeconds);
        }
        finally
        {
            _isLoading = false;
        }

        ShowStatus(
            InfoBarSeverity.Informational,
            _localization?.T("Settings.TongTemp.Status.Cleared") ?? "Cleared encrypted credentials.");
    }

    private async void ResetWidgetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_widgetActions is null)
        {
            return;
        }

        try
        {
            await _widgetActions.ResetFeatureWidgetAsync(WidgetKind.TongTemp);
            RefreshFromSettings();
            ResetTongTempRequested?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            App.Log($"[TongTempSettings] Reset widget failed: {ex.Message}");
            ShowStatus(InfoBarSeverity.Error, ex.Message);
        }
    }

    private void ShowStatus(InfoBarSeverity severity, string message)
    {
        StatusInfoBar.Severity = severity;
        StatusInfoBar.Message = message;
        StatusInfoBar.IsOpen = true;
    }
}
