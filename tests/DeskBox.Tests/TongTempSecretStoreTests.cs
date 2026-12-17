using DeskBox.Models;
using DeskBox.Services;
using Xunit;

namespace DeskBox.Tests;

public sealed class TongTempSecretStoreTests
{
    [Fact]
    public void SaveAndReload_EncryptsUrlAndKeyWithDpapi()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "deskbox-tongtemp-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TongTempSecretStore(tempDir);
            string host = "server.internal.test";
            string rawUrl = new UriBuilder("https", host, -1, "/api/temp/desk/").Uri.ToString();
            const string secretKey = "super-secret-temp-key-123";

            bool saved = store.TrySave(rawUrl, secretKey, 45, out string? error);

            Assert.True(saved, error);
            Assert.Null(error);
            Assert.True(File.Exists(store.FilePath));

            string rawDiskJson = File.ReadAllText(store.FilePath);
            Assert.DoesNotContain(host, rawDiskJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(secretKey, rawDiskJson, StringComparison.Ordinal);

            var reloaded = new TongTempSecretStore(tempDir);
            TongTempCredentialsSnapshot snapshot = reloaded.GetSnapshot();
            Assert.True(snapshot.IsConfigured);
            Assert.Equal("https://" + host, snapshot.ServerBaseUrl);
            Assert.Equal(secretKey, snapshot.ApiKey);
            Assert.Equal(45, snapshot.RefreshIntervalSeconds);

            reloaded.Clear();
            Assert.False(File.Exists(store.FilePath));
            Assert.False(reloaded.GetSnapshot().IsConfigured);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void TrySave_RejectsInvalidUrlScheme()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "deskbox-tongtemp-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TongTempSecretStore(tempDir);
            string badUrl = new UriBuilder("ftp", "invalid-host.local").Uri.ToString();
            bool saved = store.TrySave(badUrl, "key", 30, out string? error);

            Assert.False(saved);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void TongTemp_IsRegisteredAsFeatureWidget()
    {
        Assert.True(WidgetRegistry.Default.IsKnown(WidgetKind.TongTemp));
        Assert.True(WidgetRegistry.Default.CanCreateWindow(WidgetKind.TongTemp));
        Assert.True(WidgetRegistry.Default.IsImplemented(WidgetKind.TongTemp));
        Assert.True(FeatureWidgetSettings.IsFeatureWidget(WidgetKind.TongTemp));
        Assert.Equal("TongTempSettings", WidgetSettingsMenuHelper.GetSettingsSectionTag(WidgetKind.TongTemp));
    }
}
