using System.Buffers.Binary;
using Decisao.Api.Common.Problems;

namespace Decisao.Api.Common;

/// <summary>
/// The ids of the API: UUID v7, monotonic in the process (an id made in the same millisecond
/// as the last one is the last one plus one), as core.NewID of the Go API
/// </summary>
public static class Ids
{
    private static readonly Lock Gate = new();
    private static UInt128 last;

    public static Guid New()
    {
        Span<byte> bytes = stackalloc byte[16];
        lock (Gate)
        {
            Guid.CreateVersion7().TryWriteBytes(bytes, bigEndian: true, out _);
            var value = BinaryPrimitives.ReadUInt128BigEndian(bytes);
            if (value <= last)
            {
                var low = (ulong)last + 1;
                var high = (ulong)(last >> 64);
                if ((low & 0x3FFFFFFFFFFFFFFF) == 0)
                {
                    high++;
                    low = 0x8000000000000000;
                }
                value = ((UInt128)high << 64) | low;
            }
            last = value;
            BinaryPrimitives.WriteUInt128BigEndian(bytes, value);
        }
        return new Guid(bytes, bigEndian: true);
    }

    public static bool IsV7(Guid id) => id.Version == 7 && (id.Variant & 0xC) == 0x8;

    public static string NotV7Message(Guid id) =>
        $"Invalid UUID version: expected version 7, got version {id.ToString("D")[14]}";

    /// <summary>A UUID of the path: 400 when it is not one</summary>
    public static Guid FromPath(string? text) =>
        text is { Length: 36 } && Guid.TryParseExact(text, "D", out var id)
            ? id
            : throw Problem.BadRequest("Parâmetro inválido no caminho.").ToException();

    public static bool TryParse(string? text, out Guid id)
    {
        id = default;
        return text is { Length: 36 } && Guid.TryParseExact(text, "D", out id);
    }
}

/// <summary>The time of the API: instants in UTC to the microsecond (the precision of timestamptz), days in São Paulo</summary>
public static class Clock
{
    /// <summary>The offset of São Paulo (UTC-3, no daylight saving since 2019)</summary>
    public static readonly TimeSpan SaoPaulo = TimeSpan.FromHours(-3);

    /// <summary>The wall clock of São Paulo at an instant in UTC</summary>
    public static DateTime Local(DateTime utc) =>
        DateTime.SpecifyKind((utc.Kind == DateTimeKind.Local ? utc.ToUniversalTime() : utc) + SaoPaulo, DateTimeKind.Unspecified);

    /// <summary>The day in São Paulo of an instant in UTC</summary>
    public static DateOnly Day(DateTime utc) => DateOnly.FromDateTime(Local(utc));

    /// <summary>An instant as São Paulo reads it, dd/MM/yyyy (with HH:mm when time is set)</summary>
    public static string Text(DateTime utc, bool time = false) =>
        Local(utc).ToString(time ? "dd/MM/yyyy HH:mm" : "dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);

    public static DateTime Now()
    {
        var now = DateTime.UtcNow;
        return new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc);
    }

    /// <summary>Today in São Paulo (UTC-3, no daylight saving since 2019)</summary>
    public static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow + SaoPaulo);

    /// <summary>The first instant of a day in São Paulo</summary>
    public static DateTime StartOfDay(DateOnly day) => day.ToDateTime(new TimeOnly(3, 0), DateTimeKind.Utc);
}
