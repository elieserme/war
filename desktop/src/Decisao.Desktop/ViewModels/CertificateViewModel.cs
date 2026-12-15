using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Decisao.Desktop.ViewModels;

/// <summary>
/// The certificate A1 of the contingency of the NFC-e (docs/12 §4.5): the .pfx (typed or chosen with
/// "Procurar") and its password, checked and kept by <paramref name="keep"/>, which answers the reason
/// of a refusal or null; the dialog stays open while refused.
/// </summary>
public sealed partial class CertificateViewModel(Func<byte[], string, string?> keep) : DialogViewModel
{
    public override string Title => "Certificado A1 da contingência";
    public override double Width => 520;

    public string Info =>
        "O mesmo certificado A1 (.pfx) enviado em Configurações › Fiscal no sistema. Fica guardado só neste computador, " +
        "protegido para o seu usuário, e assina as NFC-e emitidas sem internet.";

    [ObservableProperty] public partial string FilePath { get; set; } = "";
    [ObservableProperty] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string Message { get; set; } = "";

    [RelayCommand]
    void Ok()
    {
        var path = FilePath.Trim().Trim('"');
        if (path.Length == 0 || !File.Exists(path))
        {
            Message = "Escolha o arquivo .pfx do certificado.";
            return;
        }
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length is 0 or > 65536)
        {
            Message = "O arquivo não parece um certificado A1 (.pfx).";
            return;
        }
        if (keep(bytes, Password) is { } refused)
        {
            Message = refused;
            return;
        }
        Close(true);
    }
}
