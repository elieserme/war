using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Decisao.Desktop.Core;
using Decisao.Desktop.Core.Api;

namespace Decisao.Desktop.ViewModels;

/// <summary>
/// A manager approves a discount above the limit at the seller's counter (docs/04 §11.1): their e-mail
/// and password go to POST /v1/auth/verify-approval, online only, and the token of 5 minutes goes with
/// the sale. A refusal stays in the dialog to try again; the seller's session is not touched.
/// </summary>
public sealed partial class ApprovalViewModel(ApiClient api, string reason) : DialogViewModel
{
    public override string Title => "Aprovação do gerente";
    public string Reason => reason;

    [ObservableProperty] public partial string Email { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string Error { get; set; } = "";
    [ObservableProperty] public partial bool Busy { get; set; }

    public string Token { get; private set; } = "";
    public string ApproverName { get; private set; } = "";
    public DateTimeOffset ExpiresAt { get; private set; }

    [RelayCommand]
    async Task Approve()
    {
        if (Busy)
            return;
        if (Email.Trim().Length == 0 || Password.Length == 0)
        {
            Error = "Digite o e-mail e a senha de quem aprova.";
            return;
        }
        Busy = true;
        Error = "";
        try
        {
            var answer = await api.PostAsync("/auth/verify-approval", new JsonObject { ["email"] = Email.Trim(), ["password"] = Password });
            Token = answer.Str("approvalToken");
            ApproverName = answer.Str("approverName");
            ExpiresAt = Json.Instant(answer.Str("expiresAt")) ?? DateTimeOffset.Now.AddMinutes(5);
            Close(Token.Length > 0);
        }
        catch (NetworkException)
        {
            Error = "A aprovação pede conexão com a internet.";
        }
        catch (ApiException e)
        {
            Error = e.FullMessage;
        }
        finally
        {
            Password = "";
            Busy = false;
        }
    }
}
