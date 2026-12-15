using Avalonia.Controls;
using Avalonia.Input;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Views;

public partial class LotPickerView : UserControl
{
    public LotPickerView() => InitializeComponent();

    void Picked(object? sender, TappedEventArgs e) => (DataContext as LotPickerViewModel)?.AddAvailableCommand.Execute(null);
}
