using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Decisao.Api.Common.Validation;
using Decisao.Infrastructure;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    [Fact]
    public async Task OperationMetricsSeparateIdleFailuresAndHttpWithoutSensitiveLabels()
    {
        await Deliver();
        using var client = Client();
        var samples = new ConcurrentQueue<(string Instrument, string Operation, string Outcome, double Value)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, owner) =>
        {
            if (instrument.Meter.Name == "Decisao.Backend") owner.EnableMeasurementEvents(instrument);
        };
        void Collect(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var fields = tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
            Assert.Equal(2, fields.Count);
            samples.Enqueue((instrument.Name, (string)fields["operation"]!, (string)fields["outcome"]!, value));
        }
        listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Collect(i, v, tags));
        listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Collect(i, v, tags));
        listener.Start();

        await Call(client, "signup", Signup(Cnpj.WithDigits("550001230061")), 201);
        using var missing = await client.GetAsync("/unknown/private-value");
        await missing.Content.ReadAsByteArrayAsync();
        Assert.Equal(404, (int)missing.StatusCode);
        var queue = new MailQueue(db.Source);
        Assert.True(await queue.Dispatch((_, _) => Task.CompletedTask, default));
        await Assert.ThrowsAsync<IOException>(() =>
            OperationMetrics.Poll("mail", () => throw new IOException(), default));
        Assert.False(await queue.Dispatch((_, _) => Task.CompletedTask, default));

        Assert.Contains(("decisao.operations", "http", "2xx", 1d), samples);
        Assert.Contains(("decisao.operations", "http", "4xx", 1d), samples);
        Assert.Contains(("decisao.operations", "mail", "processed", 1d), samples);
        Assert.Contains(("decisao.operations", "mail", "idle", 1d), samples);
        Assert.Contains(("decisao.failures", "mail", "error", 1d), samples);
        Assert.DoesNotContain(samples, x => x.Instrument == "decisao.failures" && x.Outcome is "4xx" or "idle");
        Assert.Contains(samples, x => x.Instrument == "decisao.operation.duration" &&
            x.Operation == "mail" && x.Outcome == "error" && x.Value >= 0);
    }
}
