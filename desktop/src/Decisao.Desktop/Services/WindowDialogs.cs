using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Decisao.Desktop.ViewModels;

namespace Decisao.Desktop.Services;

/// <summary>Shows a <see cref="DialogViewModel"/> in a modal window over the main one (its view from the DataTemplates).</summary>
public sealed class WindowDialogs(Func<Window?> owner) : IDialogs
{
    public async Task<bool> ShowAsync(DialogViewModel dialog)
    {
        var window = new Window
        {
            Title = dialog.Title,
            Content = new ContentControl { Content = dialog, Margin = new Avalonia.Thickness(20) },
            Width = dialog.Width,
            SizeToContent = SizeToContent.Height,
            MaxHeight = 900,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            DataContext = dialog,
        };
        window.Classes.Add("dialog");
        dialog.Closed += _ => window.Close();
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.Handled)
            {
                e.Handled = true;
                dialog.CancelCommand.Execute(null);
            }
        };
        // Closed from the title bar: the same as giving up
        window.Closing += (_, _) => dialog.Close(false);
        window.Opened += (_, _) =>
        {
            // The first field (or button) of the dialog takes the keyboard
            var first = window.GetVisualDescendantsOfType<TextBox>().FirstOrDefault();
            if (first is not null)
            {
                first.Focus();
                first.SelectAll();
            }
        };
        var parent = owner();
        if (parent is null)
        {
            window.Show();
            var done = new TaskCompletionSource<bool>();
            dialog.Closed += r => done.TrySetResult(r);
            return await done.Task;
        }
        await window.ShowDialog(parent);
        return dialog.Result ?? false;
    }
}

static class VisualExtensions
{
    public static IEnumerable<T> GetVisualDescendantsOfType<T>(this Avalonia.Visual root) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>();
}
