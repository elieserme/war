using Avalonia.Controls;
using Avalonia.Input;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Views;

public partial class CustomerPickerView : UserControl
{
    public CustomerPickerView() => InitializeComponent();

    void Picked(object? sender, TappedEventArgs e) => (DataContext as CustomerPickerViewModel)?.OkCommand.Execute(null);
}
