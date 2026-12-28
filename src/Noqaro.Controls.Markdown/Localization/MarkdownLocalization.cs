using System.Globalization;
using System.Resources;

namespace Noqaro.Controls.Markdown;

/// <summary>
/// Localization culture for <c>Noqaro.Controls.Markdown</c>.
/// Falls back to <see cref="CultureInfo.CurrentUICulture"/> when <see cref="Culture"/> is <see langword="null"/>.
/// </summary>
public static class MarkdownLocalization
{
    private static readonly ResourceManager ResourceManager = new(
        "Noqaro.Controls.Markdown.Resources.MarkdownStrings",
        typeof(MarkdownLocalization).Assembly);

    private static readonly Lock Gate = new();
    private static readonly List<Action<CultureInfo?>> Subscribers = [];
    private static CultureInfo? _culture;

    public static CultureInfo? Culture
    {
        get
        {
            lock (Gate)
                return _culture;
        }
        set
        {
            Action<CultureInfo?>[] snapshot;
            lock (Gate)
            {
                if (EqualityComparer<CultureInfo?>.Default.Equals(_culture, value))
                    return;

                _culture = value;
                snapshot = [.. Subscribers];
            }

            foreach (var subscriber in snapshot)
                subscriber(value);
        }
    }

    public static IDisposable Subscribe(Action<CultureInfo?> onCultureChanged)
    {
        ArgumentNullException.ThrowIfNull(onCultureChanged);
        lock (Gate)
            Subscribers.Add(onCultureChanged);

        return new Subscription(onCultureChanged);
    }

    public static string GetString(string key, CultureInfo? culture = null) =>
        ResourceManager.GetString(key, culture ?? Culture) ?? key;

    private sealed class Subscription(Action<CultureInfo?> handler) : IDisposable
    {
        private Action<CultureInfo?>? _handler = handler;

        public void Dispose()
        {
            var target = Interlocked.Exchange(ref _handler, null);
            if (target is null)
                return;

            lock (Gate)
                Subscribers.Remove(target);
        }
    }
}
