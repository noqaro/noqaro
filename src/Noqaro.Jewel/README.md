# Noqaro.Jewel

JetBrains Jewel-inspired Avalonia UI controls, themes, and IntelliJ New UI icons for **Noqaro extensions**.

## Installation

`Noqaro.Jewel` is automatically included when referencing `Noqaro.Sdk` (or `Noqaro.Extensibility`) in a Noqaro extension, and can also be referenced standalone in Avalonia applications:

```xml
<ItemGroup>
  <PackageReference Include="Noqaro.Sdk" Version="0.X.0" />
</ItemGroup>
```

> `Noqaro.Jewel` and its runtime dependencies are shared with the Noqaro host and automatically excluded from `.noqaro-ext` packages by `Noqaro.Sdk`. Extensions do **not** need to register `JewelTheme` or reference `Noqaro.Jewel.Fonts`—the host loads both automatically.

## Usage in Extension Views

```xml
<UserControl xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:jewel="https://noqaro.com/jewel"
             xmlns:icons="using:Noqaro.Jewel.Icons">
  <StackPanel Spacing="12">
    <jewel:GroupHeader Text="My Extension" />
    <jewel:InlineBanner Severity="Information"
                        Header="Ready"
                        Text="Styled automatically with the active Noqaro theme." />
    <jewel:Icon Key="{x:Static icons:AllIconsKeys+General.Settings}" IconSize="16" />
  </StackPanel>
</UserControl>
```
