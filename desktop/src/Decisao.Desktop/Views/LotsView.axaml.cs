using Avalonia.Controls;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Views;

public partial class LotsView : UserControl
{
    LotsViewModel? model;

    public LotsView() => InitializeComponent();

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (model is not null)
            model.FocusSearch -= FocusSearch;
        model = DataContext as LotsViewModel;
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
