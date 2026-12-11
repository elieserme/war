using Avalonia.Controls;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Views;

public partial class ServiceOrdersView : UserControl
{
    ServiceOrdersViewModel? model;

    public ServiceOrdersView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (model is not null)
            model.FocusSearch -= FocusSearch;
        model = DataContext as ServiceOrdersViewModel;
        if (model is not null)
            model.FocusSearch += FocusSearch;
        base.OnDataContextChanged(e);
    }

    void FocusSearch()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }
}
