using Avalonia;
using Avalonia.Data;

namespace Noqaro.Jewel.Controls.Utils;

internal sealed class BindingEvaluator : StyledElement, IDisposable
{
    public static readonly StyledProperty<object?> ValueProperty =
        AvaloniaProperty.Register<BindingEvaluator, object?>("Value");

    public static readonly StyledProperty<object?> TwoWayValueProperty =
        AvaloniaProperty.Register<BindingEvaluator, object?>("TwoWayValue", defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<object?> EditValueProperty =
        AvaloniaProperty.Register<BindingEvaluator, object?>(
            "EditValue",
            defaultBindingMode: BindingMode.TwoWay,
            enableDataValidation: true);

    private readonly StyledProperty<object?> _property;
    private BindingExpressionBase? _expression;

    public BindingEvaluator(BindingBase binding, bool twoWay = false)
        : this(binding, twoWay ? TwoWayValueProperty : ValueProperty)
    {
    }

    private BindingEvaluator(BindingBase binding, StyledProperty<object?> property)
    {
        Binding = binding;
        _property = property;
        _expression = Bind(_property, binding);
    }

    public static BindingEvaluator CreateForEditing(BindingBase binding) => new(CreateEditBinding(binding), EditValueProperty);

    public Exception? LastWriteError { get; private set; }

    public BindingBase Binding { get; }

    public object? Value => GetValue(_property);

    public event EventHandler? ValueChanged;

    public object? Evaluate(object? dataContext, bool refresh = false)
    {
        if (!ReferenceEquals(DataContext, dataContext))
            DataContext = dataContext;
        else if (refresh)
            _expression?.UpdateTarget();

        return GetValue(_property);
    }

    public void Write(object? value)
    {
        SetValue(_property, value);
        _expression?.UpdateTarget();
    }

    public Exception? WriteForEditing(object? value)
    {
        LastWriteError = null;

        // 先按数据重新读一次：上次写入失败时目标上还留着那次的文字，再写同样的文字不会触发写入（也就不会再报错）。
        _expression?.UpdateTarget();
        LastWriteError = null;
        SetValue(_property, value);
        var error = LastWriteError;

        if (error is null)
            _expression?.UpdateTarget();

        return error;
    }

    public void ClearHandlers() => ValueChanged = null;

    public void Dispose()
    {
        ValueChanged = null;
        _expression?.Dispose();
        _expression = null;
        DataContext = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == _property)
            ValueChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void UpdateDataValidation(AvaloniaProperty property, BindingValueType state, Exception? error)
    {
        base.UpdateDataValidation(property, state, error);

        // INotifyDataErrorInfo 的错误（DataValidationException）是“写进去了、但数据认为有错”，不算写入失败。
        if (property == EditValueProperty && error is not null && error is not DataValidationException)
            LastWriteError = error;
    }

    public static BindingBase CreateSortBinding(BindingBase binding) =>
        CloneUnformattedBinding(binding, BindingMode.OneWay);

    public static BindingBase CreateEditBinding(BindingBase binding) =>
        CloneUnformattedBinding(binding, BindingMode.TwoWay);

    private static BindingBase CloneUnformattedBinding(BindingBase binding, BindingMode mode)
    {
        if (binding is not CompiledBinding compiled ||
            (compiled.StringFormat is null &&
             compiled.TargetNullValue == AvaloniaProperty.UnsetValue &&
             compiled.FallbackValue == AvaloniaProperty.UnsetValue))
        {
            return binding;
        }

        return new CompiledBinding
        {
            Path = compiled.Path,
            Source = compiled.Source,
            Converter = compiled.Converter,
            ConverterCulture = compiled.ConverterCulture,
            ConverterParameter = compiled.ConverterParameter,
            Mode = mode,
        };
    }

    public static bool IsReadOnlyMode(BindingBase binding)
    {
        var mode = binding switch
        {
            CompiledBinding c => c.Mode,
            ReflectionBinding r => r.Mode,
            _ => BindingMode.Default,
        };

        return mode is BindingMode.OneWay or BindingMode.OneTime;
    }
}
