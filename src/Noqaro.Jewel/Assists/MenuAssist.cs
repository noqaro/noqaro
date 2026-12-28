using Avalonia;
using Avalonia.Controls.Primitives;

namespace Noqaro.Jewel.Assists;

public sealed class MenuAssist
{
    /// <summary>
    /// Whether menu access-key mnemonics always render underlines. Defaults to <see langword="true"/>.
    /// </summary>
    public static readonly AttachedProperty<bool> AlwaysShowAccessKeysProperty =
        AvaloniaProperty.RegisterAttached<MenuAssist, Visual, bool>(
            "AlwaysShowAccessKeys",
            defaultValue: true,
            inherits: true);

    /// <summary>
    /// Bridges <see cref="AlwaysShowAccessKeysProperty"/> onto <see cref="AccessText.ShowAccessKeyProperty"/> across popups.
    /// </summary>
    public static readonly AttachedProperty<bool> SyncAccessKeysProperty =
        AvaloniaProperty.RegisterAttached<MenuAssist, Visual, bool>("SyncAccessKeys");

    static MenuAssist()
    {
        SyncAccessKeysProperty.Changed.AddClassHandler<Visual>((target, _) => ApplyAccessKeyVisibility(target));
        AlwaysShowAccessKeysProperty.Changed.AddClassHandler<Visual>((target, _) =>
        {
            if (GetSyncAccessKeys(target))
            {
                ApplyAccessKeyVisibility(target);
            }
        });
    }

    private MenuAssist()
    {
    }

    public static bool GetAlwaysShowAccessKeys(Visual element) =>
        element.GetValue(AlwaysShowAccessKeysProperty);

    public static void SetAlwaysShowAccessKeys(Visual element, bool value) =>
        element.SetValue(AlwaysShowAccessKeysProperty, value);

    public static bool GetSyncAccessKeys(Visual element) =>
        element.GetValue(SyncAccessKeysProperty);

    public static void SetSyncAccessKeys(Visual element, bool value) =>
        element.SetValue(SyncAccessKeysProperty, value);

    private static void ApplyAccessKeyVisibility(Visual target)
    {
        if (GetSyncAccessKeys(target))
        {
            if (GetAlwaysShowAccessKeys(target))
            {
                target.SetValue(AccessText.ShowAccessKeyProperty, true);
            }
            else
            {
                target.ClearValue(AccessText.ShowAccessKeyProperty);
            }
        }
        else
        {
            target.ClearValue(AccessText.ShowAccessKeyProperty);
        }
    }
}
