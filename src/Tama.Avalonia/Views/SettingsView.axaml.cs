using Avalonia.Controls;
using Avalonia.Input;
using Tama.Avalonia.ViewModels;

namespace Tama.Avalonia.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void OnCodeFieldGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (DataContext is SettingsViewModel settings)
            settings.IsTrustedDeviceCodeEntryFocused = true;
    }

    private void OnCodeFieldLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (DataContext is SettingsViewModel settings)
            settings.IsTrustedDeviceCodeEntryFocused = false;
    }
}
