using CommunityToolkit.Mvvm.ComponentModel;
using Noqaro.Extensibility;
using Noqaro.Workbench.Shell.Threading;
using R3;

namespace Noqaro.Workbench;

public abstract class ViewModelBase : ObservableObject
{
    protected ViewModelBase()
    {
    }

    protected ViewModelBase(ILocalization localization, IUiDispatcher? ui = null)
    {
        ArgumentNullException.ThrowIfNull(localization);

        var weakSelf = new WeakReference<ViewModelBase>(this);
        IDisposable? subscription = null;
        subscription = localization.Culture.Skip(1).Subscribe(_ =>
        {
            if (!weakSelf.TryGetTarget(out var vm))
            {
                subscription?.Dispose();
                return;
            }

            if (ui is not null && !ui.CheckAccess())
                ui.Post(vm.NotifyLocaleChangedCore);
            else
                vm.NotifyLocaleChangedCore();
        });
    }

    private void NotifyLocaleChangedCore()
    {
        OnLocaleChanged();
        OnPropertyChanged(string.Empty);
    }

    protected virtual void OnLocaleChanged()
    {
    }
}
