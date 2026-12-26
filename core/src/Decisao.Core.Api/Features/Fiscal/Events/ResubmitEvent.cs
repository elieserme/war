namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    // Reuse the reserved sequence or number range after a lost response. A new reservation would create another event.
    private static async Task<WorkerFiscalEventResponse?> ResubmitEventAsync(
        FiscalWorkerClient worker, FiscalEventRow ev, SealedCertificatePayload cert,
        string companyId, string state, string? docAccessKey, CancellationToken ct)
    {
        if (ev.Kind == "correction" && !string.IsNullOrWhiteSpace(docAccessKey) && ev.Sequence.HasValue)
        {
            return await worker.SendCartaCorrecaoAsync(new WorkerCceNfeRequest(
                UfCode: LocalNfseService.UfToIbgeCode(state),
                Production: ev.Environment == "producao",
                PfxBase64: cert.PfxBase64,
                Password: cert.Password,
                EmitterCnpj: companyId,
                AccessKey: docAccessKey,
                SequenceNumber: ev.Sequence.Value,
                CorrectionText: ev.Text), ct);
        }
        else if (ev.Kind == "inutilization" && ev.Series.HasValue && ev.NumberStart.HasValue && ev.NumberEnd.HasValue && ev.Year.HasValue)
        {
            return await worker.InutilizarAsync(new WorkerInutilizarNfeRequest(
                UfCode: LocalNfseService.UfToIbgeCode(state),
                Model: ev.Model,
                Production: ev.Environment == "producao",
                PfxBase64: cert.PfxBase64,
                Password: cert.Password,
                EmitterCnpj: companyId,
                YearTwoDigits: ev.Year.Value % 100,
                Series: ev.Series.Value,
                NumberStart: ev.NumberStart.Value,
                NumberEnd: ev.NumberEnd.Value,
                Justification: ev.Text), ct);
        }
        return null;
    }
}
