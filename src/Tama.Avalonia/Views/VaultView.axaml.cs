using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Tama.Avalonia.ViewModels;

namespace Tama.Avalonia.Views;

public partial class VaultView : UserControl
{
    private VaultViewModel? _vm;

    public VaultView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        DetachedFromVisualTree += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
            _vm = null;
        };
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm is not null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as VaultViewModel;
        if (_vm is not null) _vm.PropertyChanged += OnVmPropertyChanged;
        ApplyLayout();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(VaultViewModel.IsCompact)) ApplyLayout();
    }

    private void ApplyLayout()
    {
        var compact = _vm?.IsCompact == true;
        RootGrid.Margin = compact ? new Thickness(8, 4, 8, 0) : new Thickness(12, 8, 16, 12);
        RootGrid.ColumnDefinitions = compact
            ? new ColumnDefinitions("*")
            : new ColumnDefinitions("396,Auto,*");
        Grid.SetColumnSpan(ListPane, 1);
    }
}
