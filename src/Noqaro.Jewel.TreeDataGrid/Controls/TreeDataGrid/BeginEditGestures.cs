namespace Noqaro.Jewel.Controls;

[Flags]
public enum BeginEditGestures
{
    None = 0x00,

    F2 = 0x01,

    Tap = 0x02,

    DoubleTap = 0x04,

    TextInput = 0x08,

    WhenSelected = 0x1000,

    Default = F2 | DoubleTap,
}
