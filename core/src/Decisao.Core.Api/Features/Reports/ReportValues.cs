using System.Globalization;
using Decisao.Core.Api.Features.Finance;

namespace Decisao.Core.Api.Features.Reports;

public static partial class ReportsEndpoints
{
    private static string Money(decimal v) => FinanceLedgerService.Scale2(v).ToString("0.00", CultureInfo.InvariantCulture);
    private static string Qty(decimal v) => Math.Round(v, 4, MidpointRounding.AwayFromZero).ToString("F4", CultureInfo.InvariantCulture);
    private static string Percent(decimal part, decimal whole) =>
        whole == 0m ? "0.00" : Math.Round((part * 100m) / whole, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    private static string TranslateSalesStatus(string s) => s switch
    {
        "draft" => "Rascunho",
        "quote" => "Orçamento",
        "confirmed" => "Confirmado",
        "completed" => "Concluído",
        "cancelled" => "Cancelado",
        "expired" => "Expirado",
        _ => s
    };

    private static string TranslateServiceOrderStatus(string s) => s switch
    {
        "open" => "Aberta",
        "diagnosing" => "Em diagnóstico",
        "awaiting_approval" => "Aguardando aprovação",
        "approved" => "Aprovada",
        "in_progress" => "Em execução",
        "awaiting_parts" => "Aguardando peças",
        "completed" => "Concluída",
        "delivered" => "Entregue",
        "cancelled" => "Cancelada",
        _ => s
    };

    private static string TranslateFinancialStatus(string s) => s switch
    {
        "open" => "Em aberto",
        "partial" => "Parcial",
        "paid" => "Pago",
        "cancelled" => "Cancelado",
        _ => s
    };

    private static string TranslateStockReason(string s) => s switch
    {
        "initial" => "Saldo inicial",
        "purchase" => "Compra",
        "sale" => "Venda",
        "sale_return" => "Devolução de venda",
        "service_order" => "Ordem de serviço",
        "service_order_return" => "Estorno de OS",
        "adjustment" => "Ajuste",
        "transfer_in" => "Transferência (entrada)",
        "transfer_out" => "Transferência (saída)",
        "inventory" => "Inventário",
        "loss" => "Perda",
        "internal_use" => "Uso interno",
        "reversal" => "Estorno",
        _ => s
    };
}
