using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Noqaro.Controls.Markdown;

namespace Noqaro.Workbench.Features.Knowledge;

internal sealed partial class KnowledgeImageLightboxViewModel : ObservableObject
{
    private readonly MarkdownImageViewport _viewport;
    private readonly Action _close;

    public KnowledgeImageLightboxViewModel(
        MarkdownImageViewport viewport,
        string? title,
        Action close)
    {
        _viewport = viewport;
        _close = close;
        Title = title ?? string.Empty;
        HasTitle = !string.IsNullOrWhiteSpace(title);

        _viewport.ZoomChanged += OnViewportZoomChanged;
        _viewport.BackdropClicked += OnBackdropClicked;
        SyncZoomState();
    }

    public MarkdownImageViewport Viewport => _viewport;
    public string Title { get; }
    public bool HasTitle { get; }

    [ObservableProperty]
    public partial string ZoomPercentText { get; private set; } = "100%";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ZoomInCommand))]
    public partial bool CanZoomIn { get; private set; } = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ZoomOutCommand))]
    public partial bool CanZoomOut { get; private set; } = true;

    [RelayCommand(CanExecute = nameof(CanZoomOut))]
    private void ZoomOut() => _viewport.ZoomOut();

    [RelayCommand(CanExecute = nameof(CanZoomIn))]
    private void ZoomIn() => _viewport.ZoomIn();

    [RelayCommand]
    private void FitToWindow() => _viewport.ResetToFit();

    [RelayCommand]
    private void ActualSize() => _viewport.SetActualSize();

    [RelayCommand]
    private void Close() => _close();

    public void Detach()
    {
        _viewport.ZoomChanged -= OnViewportZoomChanged;
        _viewport.BackdropClicked -= OnBackdropClicked;
        _viewport.StopAnimation();
    }

    private void OnViewportZoomChanged(object? sender, EventArgs e) => SyncZoomState();

    private void OnBackdropClicked(object? sender, EventArgs e) => _close();

    private void SyncZoomState()
    {
        ZoomPercentText = $"{(int)Math.Round(_viewport.EffectiveZoom * 100)}%";
        CanZoomIn = _viewport.CanZoomIn;
        CanZoomOut = _viewport.CanZoomOut;
    }
}
