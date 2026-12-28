using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Noqaro.Controls.Markdown;

namespace Noqaro.Workbench.Features.Knowledge;

internal sealed partial class KnowledgeImageLightboxView : UserControl
{
    private KnowledgeImageLightboxViewModel? _vm;

    public KnowledgeImageLightboxView()
    {
        InitializeComponent();
    }

    public static KnowledgeImageLightboxView? TryShow(
        Visual anchor,
        MarkdownImageViewport viewport,
        string? title,
        Action? onClosed = null)
    {
        var overlay = OverlayLayer.GetOverlayLayer(anchor);
        if (overlay is null)
            return null;

        KnowledgeImageLightboxView? view = null;
        EventHandler<AvaloniaPropertyChangedEventArgs>? overlayBoundsHandler = null;
        bool closed = false;

        void CloseCore()
        {
            if (closed)
                return;
            closed = true;

            if (overlayBoundsHandler is not null)
                overlay.PropertyChanged -= overlayBoundsHandler;

            view?._vm?.Detach();
            if (view is not null)
                overlay.Children.Remove(view);
            onClosed?.Invoke();
        }

        var vm = new KnowledgeImageLightboxViewModel(viewport, title, CloseCore);
        view = new KnowledgeImageLightboxView
        {
            _vm = vm,
            DataContext = vm,
        };

        Canvas.SetLeft(view, 0);
        Canvas.SetTop(view, 0);
        view.SyncToOverlaySize(overlay.Bounds.Size);

        overlayBoundsHandler = (_, e) =>
        {
            if (e.Property == BoundsProperty)
                view.SyncToOverlaySize(overlay.Bounds.Size);
        };
        overlay.PropertyChanged += overlayBoundsHandler;

        overlay.Children.Add(view);
        Dispatcher.UIThread.Post(() => view.Focus(), DispatcherPriority.Input);
        return view;
    }

    public void Close() => _vm?.CloseCommand.Execute(null);

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _vm?.Detach();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_vm is null)
            return;

        switch (e.Key)
        {
            case Key.Escape:
                _vm.CloseCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.OemPlus:
            case Key.Add:
                if (_vm.ZoomInCommand.CanExecute(null))
                    _vm.ZoomInCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.OemMinus:
            case Key.Subtract:
                if (_vm.ZoomOutCommand.CanExecute(null))
                    _vm.ZoomOutCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.D0:
            case Key.NumPad0:
                _vm.FitToWindowCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    private void SyncToOverlaySize(Size size)
    {
        if (size.Width > 0 && size.Height > 0)
        {
            Width = size.Width;
            Height = size.Height;
        }
    }
}
