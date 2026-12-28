using Noqaro.Extensibility;
using Noqaro.Workbench.Runtime;
using Noqaro.Workbench.Shell.Threading;

namespace Noqaro.Workbench.Features.Terminal;

internal sealed class TerminalTabViewModel : IViewTab
{
    private readonly IViewTabContext _tab;

    public TerminalTabViewModel(
        IViewTabContext tab,
        TerminalProfileService profiles,
        TerminalLauncher launcher,
        IUiDispatcher ui,
        ILocalization localization)
    {
        _tab = tab;

        var profileId = ExtractProfileId(tab.InstanceKey);
        var profile = profiles.ResolveProfile(profileId);

        Session = new TerminalSessionViewModel(
            $"term_tab_{tab.InstanceKey}",
            profile,
            profiles,
            launcher,
            ui,
            localization,
            onTitleChanged: UpdateHeader,
            onCloseRequested: () => _tab.CloseAsync().ObserveBackground());

        UpdateHeader(Session.DisplayTitle);
        Session.Start();
    }

    public TerminalSessionViewModel Session { get; }

    private void UpdateHeader(string title)
    {
        var tooltip = string.Equals(title, Session.WorkingDirectory, StringComparison.OrdinalIgnoreCase)
            ? title
            : $"{title} — {Session.WorkingDirectory}";
        _tab.SetHeader(new ViewTabHeader(title, Tooltip: tooltip));
    }

    private static string ExtractProfileId(string instanceKey)
    {
        if (instanceKey.Length == 0)
            return string.Empty;

        var slash = instanceKey.IndexOf('/');
        return slash > 0 ? instanceKey[..slash] : instanceKey;
    }

    public ValueTask DisposeAsync() => Session.DisposeAsync();
}
