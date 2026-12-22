using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Decisao.Core.Api.Features.Reports;

internal static class Typst
{
    private static readonly SemaphoreSlim Slots = new(Math.Clamp(Environment.ProcessorCount / 2, 1, 4));

    internal static async Task WriteAsync<T>(Stream output, string template, T data,
        JsonTypeInfo<T> type, byte[]? logo, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        await Slots.WaitAsync(timeout.Token);
        try
        {
            var dir = Directory.CreateTempSubdirectory("core-report-").FullName;
            try
            {
                var token = timeout.Token;
                if (logo is { Length: > 0 })
                    await File.WriteAllBytesAsync(Path.Combine(dir, "logo.bin"), logo, token);
                await using (var json = File.Create(Path.Combine(dir, "report.json")))
                    await JsonSerializer.SerializeAsync(json, data, type, token);
                File.Copy(Path.Combine(AppContext.BaseDirectory, "Templates", template), Path.Combine(dir, "report.typ"));

                var start = new ProcessStartInfo("typst")
                {
                    WorkingDirectory = dir,
                    UseShellExecute = false,
                    RedirectStandardError = true,
                    ArgumentList = { "compile", "--format", "pdf", "--root", ".", "--jobs", "1", "report.typ", "report.pdf" }
                };
                using var process = Process.Start(start) ?? throw new InvalidOperationException("Typst unavailable.");
                var errors = process.StandardError.ReadToEndAsync(token);
                try
                {
                    await process.WaitForExitAsync(token);
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync(CancellationToken.None);
                    }
                }
                await errors;
                if (process.ExitCode != 0) throw new InvalidOperationException($"Typst failed ({process.ExitCode}).");
                await using var pdf = File.OpenRead(Path.Combine(dir, "report.pdf"));
                await pdf.CopyToAsync(output, ct);
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        finally
        {
            Slots.Release();
        }
    }
}
