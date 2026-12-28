using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Noqaro.Controls.Editor.Display;
using Noqaro.Text;
using R3;

namespace Noqaro.Controls.Editor;

/// <summary>
/// Code and text editor control.
/// </summary>
public sealed class EditorView : TemplatedControl
{
    public static readonly StyledProperty<EditorSession> SessionProperty =
        AvaloniaProperty.Register<EditorView, EditorSession>(
            nameof(Session),
            coerce: static (owner, value) => value ?? ((EditorView)owner)._fallbackSession);

    public static readonly StyledProperty<EditorViewOptions> OptionsProperty =
        AvaloniaProperty.Register<EditorView, EditorViewOptions>(
            nameof(Options),
            defaultValue: EditorViewOptions.Default,
            coerce: static (_, value) => value ?? EditorViewOptions.Default);

    public static readonly StyledProperty<KeyMap> KeyMapProperty =
        AvaloniaProperty.Register<EditorView, KeyMap>(
            nameof(KeyMap),
            defaultValue: KeyMap.Default,
            coerce: static (_, value) => value ?? KeyMap.Default);

    public static readonly StyledProperty<IDataTemplate?> BlockTemplateProperty =
        AvaloniaProperty.Register<EditorView, IDataTemplate?>(nameof(BlockTemplate));

    private readonly EditorSession _fallbackSession = EditorSession.CreateEmpty();
    private readonly ReactiveProperty<ViewportMetrics> _viewportMetrics = new(default);
    private readonly List<IEditorFeature> _installedFeatures = [];

    private EditorSearchHeaderBar? _searchBar;
    private EditorGutter? _gutter;
    private ScrollViewer? _scrollViewer;
    private EditorSurface? _surface;
    private EditorStickyHeader? _stickyHeader;
    private EditorOverviewRuler? _overviewRuler;
    private bool _isAttachedToVisualTree;

    public EditorInputPipeline Inputs { get; } = new();
    public AnchoredOverlayHost Overlays { get; }
    public GutterLaneHost GutterLanes { get; } = new();
    public ReadOnlyReactiveProperty<ViewportMetrics> Viewport => _viewportMetrics;
    public IReadOnlyList<IEditorFeature> Features => _installedFeatures;

    internal EditorSurface? Surface => _surface;
    internal EditorStickyHeader? StickyHeader => _stickyHeader;
    internal EditorOverviewRuler? OverviewRuler => _overviewRuler;
    internal EditorGutter? Gutter => _gutter;
    internal EditorSearchHeaderBar? SearchBar => _searchBar;
    internal ScrollViewer? ScrollViewer => _scrollViewer;

    public bool TryGetViewportRectForOffset(ByteOffset offset, out Rect rect, Affinity affinity = Affinity.Forward)
    {
        if (_surface is not null && _surface.TryGetViewportRectForOffset(offset, out Rect surfaceRect, affinity))
        {
            Point? pt = _surface.TranslatePoint(surfaceRect.TopLeft, this);
            rect = pt is not null ? new Rect(pt.Value, surfaceRect.Size) : surfaceRect;
            return true;
        }

        rect = default;
        return false;
    }

    public event Action<CodeLens>? CodeLensInvoked;
    public event Action<InlayHint>? InlayHintInvoked;

    /// <summary>
    /// Optional callback returning custom <see cref="MenuItem"/> / <see cref="Separator"/> controls appended to the built-in context menu.
    /// </summary>
    public Func<EditorContextMenuContext, IReadOnlyList<Control>>? ContextMenuCustomizer { get; set; }

    public EditorView()
    {
        Overlays = new AnchoredOverlayHost(this);
        SetCurrentValue(SessionProperty, _fallbackSession);
    }

    /// <summary>
    /// Always non-null <see cref="EditorSession"/>. Coerces unbound/null XAML bindings to an internal empty session.
    /// </summary>
    public EditorSession Session
    {
        get => GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    public EditorViewOptions Options
    {
        get => GetValue(OptionsProperty);
        set => SetValue(OptionsProperty, value);
    }

    public KeyMap KeyMap
    {
        get => GetValue(KeyMapProperty);
        set => SetValue(KeyMapProperty, value);
    }

    public IDataTemplate? BlockTemplate
    {
        get => GetValue(BlockTemplateProperty);
        set => SetValue(BlockTemplateProperty, value);
    }

    public void InstallFeature(IEditorFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (_installedFeatures.Contains(feature))
            return;

        _installedFeatures.Add(feature);
        if (_isAttachedToVisualTree)
            feature.Attach(this);
    }

    public bool UninstallFeature(IEditorFeature feature)
    {
        ArgumentNullException.ThrowIfNull(feature);
        if (!_installedFeatures.Remove(feature))
            return false;

        if (_isAttachedToVisualTree)
            feature.Detach();
        return true;
    }

    public void FocusSurface() => _surface?.Focus();

    public void ScrollToLine(int documentLine, bool centerInViewport = true) =>
        _surface?.ScrollToLine(documentLine, centerInViewport);

    public void RevealPrimaryCaret() => _surface?.RevealPrimaryCaret();

    public void RevealByteSpan(Interval<ByteOffset> span) => _surface?.RevealByteSpan(span);

    public EditorHitResult HitTestSurface(Point pointInEditor)
    {
        if (_surface is null)
            return EditorHitResult.Empty;

        Point? pt = this.TranslatePoint(pointInEditor, _surface);
        return pt is not null ? _surface.HitTest(pt.Value) : EditorHitResult.Empty;
    }

    internal void FocusSearchInput() => _searchBar?.FocusSearchInput();
    internal void RaiseCodeLensInvoked(CodeLens lens) => CodeLensInvoked?.Invoke(lens);
    internal void RaiseInlayHintInvoked(InlayHint hint) => InlayHintInvoked?.Invoke(hint);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (_surface is not null)
        {
            _surface.FrameChanged -= OnSurfaceFrameChanged;
            _surface.OwnerView = null;
        }

        _searchBar = e.NameScope.Find<EditorSearchHeaderBar>("PART_SearchBar");
        _gutter = e.NameScope.Find<EditorGutter>("PART_Gutter");
        _scrollViewer = e.NameScope.Find<ScrollViewer>("PART_ScrollViewer");
        _surface = e.NameScope.Find<EditorSurface>("PART_Surface");
        _stickyHeader = e.NameScope.Find<EditorStickyHeader>("PART_StickyHeader");
        _overviewRuler = e.NameScope.Find<EditorOverviewRuler>("PART_OverviewRuler");

        if (_surface is not null)
        {
            _surface.OwnerView = this;
            _surface.SetOptions(Options);
            _surface.BindSession(Session);
            _surface.FrameChanged += OnSurfaceFrameChanged;
        }

        if (_gutter is not null)
        {
            _gutter.LaneHost = GutterLanes;
            _gutter.BindSurface(_surface);
        }

        _stickyHeader?.Bind(_surface, _gutter);
        _overviewRuler?.BindSurface(_surface);
        _searchBar?.BindSession(Session);

        UpdateScrollBarPolicy(Options);
        PublishViewportMetrics();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SessionProperty)
        {
            EditorSession nextSession = Session;
            Overlays.CloseAll();
            _surface?.BindSession(nextSession);
            _searchBar?.BindSession(nextSession);
            PublishViewportMetrics();
        }
        else if (change.Property == OptionsProperty)
        {
            EditorViewOptions nextOptions = Options;
            _surface?.SetOptions(nextOptions);
            UpdateScrollBarPolicy(nextOptions);
            _gutter?.InvalidateMeasure();
            _overviewRuler?.InvalidateMeasure();
            _stickyHeader?.InvalidateMeasure();
        }
        else if (change.Property == BlockTemplateProperty)
        {
            _surface?.InvalidateMeasure();
            _surface?.InvalidateVisual();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_isAttachedToVisualTree)
        {
            _isAttachedToVisualTree = true;
            foreach (IEditorFeature feature in _installedFeatures)
                feature.Attach(this);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Overlays.CloseAll();
        if (_isAttachedToVisualTree)
        {
            _isAttachedToVisualTree = false;
            foreach (IEditorFeature feature in _installedFeatures)
                feature.Detach();
        }
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateScrollBarPolicy(EditorViewOptions options)
    {
        if (_scrollViewer is null)
            return;

        _scrollViewer.HorizontalScrollBarVisibility = options.WrapMode == EditorWrapMode.Viewport
            ? ScrollBarVisibility.Disabled
            : ScrollBarVisibility.Auto;
    }

    private void OnSurfaceFrameChanged()
    {
        PublishViewportMetrics();
        Overlays.RepositionAll();
    }

    private void PublishViewportMetrics()
    {
        if (_surface?.CurrentFrame is not { } frame)
            return;

        int firstLine = frame.VisibleRows.IsEmpty ? 0 : frame.VisibleRows[0].Descriptor.DocumentLine;
        int lastLine = frame.VisibleRows.IsEmpty ? 0 : frame.VisibleRows[^1].Descriptor.DocumentLine;

        var metrics = new ViewportMetrics(
            FirstVisibleLine: firstLine,
            LastVisibleLine: lastLine,
            VerticalOffset: frame.ScrollOffset.Y,
            HorizontalOffset: frame.ScrollOffset.X,
            ViewportWidth: frame.ViewportSize.Width,
            ViewportHeight: frame.ViewportSize.Height,
            ExtentHeight: frame.ScrollExtent.Height);

        if (_viewportMetrics.Value != metrics)
            _viewportMetrics.Value = metrics;
    }
}
