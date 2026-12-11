using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Decisao.Desktop.ViewModels;

/// <summary>
/// A modal of the app (a message, a question, the payment, the customer...): the window that shows it
/// closes when <see cref="Close"/> is called, with the result. The view comes from the DataTemplates
/// of App.axaml, so a test drives the view model without a window.
/// </summary>
public abstract partial class DialogViewModel : ObservableObject
{
    public abstract string Title { get; }

    /// <summary>The size the dialog opens with (it may grow with the content up to the screen).</summary>
    public virtual double Width => 440;

    public event Action<bool>? Closed;

    public bool? Result { get; private set; }

    public void Close(bool result)
    {
        if (Result is not null)
            return;
        Result = result;
        Closed?.Invoke(result);
    }

    /// <summary>Esc: false unless the dialog says otherwise.</summary>
    [RelayCommand]
    protected virtual void Cancel() => Close(false);
}

/// <summary>A message, or a question with yes and no.</summary>
public sealed partial class MessageViewModel(string title, string text, bool question = false, string yes = "Sim", string no = "Não")
    : DialogViewModel
{
    public override string Title => title;
    public string Text => text;
    public bool Question => question;
    public string YesText => question ? yes : "OK";
    public string NoText => no;

    [RelayCommand]
    void Yes() => Close(true);
}

/// <summary>A value typed by the operator (a quantity, a discount, the opening of the cash).</summary>
public sealed partial class InputViewModel : DialogViewModel
{
    readonly string title;

    public InputViewModel(string title, string prompt, string text)
    {
        this.title = title;
        Prompt = prompt;
        Text = text;
    }

    public override string Title => title;
    public string Prompt { get; }

    [ObservableProperty]
    public partial string Text { get; set; }

    [RelayCommand]
    void Ok() => Close(true);
}

/// <summary>How the view models open a modal; the app shows a window, the tests answer in code.</summary>
public interface IDialogs
{
    Task<bool> ShowAsync(DialogViewModel dialog);
}

public static class DialogsExtensions
{
    public static Task AlertAsync(this IDialogs dialogs, string title, string text) =>
        dialogs.ShowAsync(new MessageViewModel(title, text));

    public static Task<bool> ConfirmAsync(this IDialogs dialogs, string title, string text, string yes = "Sim", string no = "Não") =>
        dialogs.ShowAsync(new MessageViewModel(title, text, true, yes, no));

    /// <summary>The text typed, or null when given up.</summary>
    public static async Task<string?> InputAsync(this IDialogs dialogs, string title, string prompt, string text = "")
    {
        var input = new InputViewModel(title, prompt, text);
        return await dialogs.ShowAsync(input) ? input.Text : null;
    }
}
