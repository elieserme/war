namespace Decisao.Api.Fiscal;

/// <summary>All fiscal handlers use the authenticated request's context and transaction.</summary>
internal sealed class FiscalServices(FiscalContext context)
{
    internal FiscalConfigurationService Configuration => new(context);
    internal FiscalMonitoringService Monitoring => new(context);
    internal FiscalTaxService Tax => new(context);
    internal FiscalReferencesService References => new(context, Tax);
    internal FiscalDocumentsService Documents => new(context, Tax);
    internal FiscalSefinService Sefin => new(context);
    internal FiscalSimulationService Simulation => new(context);
}
