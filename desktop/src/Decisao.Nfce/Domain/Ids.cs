using System.Buffers.Binary;

namespace Decisao.Domain;

/// <summary>
/// The ids of the API: UUID v7, monotonic in the process (an id made in the same millisecond
/// as the last one is the last one plus one), as core.NewID of the Go API
/// </summary>
public static class Ids
{
    private static readonly Lock Gate = new();
    private static UInt128 last;

    /// <summary>Allocates a time-ordered UUID v7 even for calls in the same millisecond.</summary>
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

    /// <summary>Checks the UUID version and variant before accepting a client identifier.</summary>
    public static bool IsV7(Guid id) => id.Version == 7 && (id.Variant & 0xC) == 0x8;
}
