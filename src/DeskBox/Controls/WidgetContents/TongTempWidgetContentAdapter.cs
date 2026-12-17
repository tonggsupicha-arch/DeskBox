using DeskBox.Models;
using DeskBox.Services;
using Microsoft.UI.Xaml;

namespace DeskBox.Controls.WidgetContents;

public sealed class TongTempWidgetContentAdapter : WidgetContentAdapterBase
{
    private bool _isWindowVisible = true;
    private bool _isCompactCollapsed;

    public TongTempWidgetContentAdapter(
        WidgetConfig config,
        LocalizationService localizationService,
        TongTempSecretStore? secretStore = null)
        : base(
            config,
            () => new TongTempWidgetContent(localizationService, secretStore))
    {
    }

    protected override void OnViewMaterialized(FrameworkElement view)
    {
        base.OnViewMaterialized(view);
        if (view is TongTempWidgetContent content)
        {
            content.OnWindowVisibilityChanged(_isWindowVisible);
            content.OnCompactStateChanged(_isCompactCollapsed);
        }
    }

    public override Task InitializeAsync()
    {
        return MaterializedView is TongTempWidgetContent content
            ? content.InitializeAsync()
            : Task.CompletedTask;
    }

    public override Task RefreshAsync()
    {
        return MaterializedView is TongTempWidgetContent content
            ? content.RefreshAsync()
            : Task.CompletedTask;
    }

    public override void OnWindowVisibilityChanged(bool visible)
    {
        _isWindowVisible = visible;
        (MaterializedView as TongTempWidgetContent)?.OnWindowVisibilityChanged(visible);
    }

    public override void OnCompactStateChanged(bool collapsed)
    {
        _isCompactCollapsed = collapsed;
        (MaterializedView as TongTempWidgetContent)?.OnCompactStateChanged(collapsed);
    }

    protected override void OnHibernatingView(FrameworkElement view)
    {
        (view as TongTempWidgetContent)?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            (MaterializedView as TongTempWidgetContent)?.Dispose();
        }

        base.Dispose(disposing);
    }
}
