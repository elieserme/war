using System.Globalization;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    private static readonly JsonEncodedText IdPropertyName = JsonEncodedText.Encode("id");

    public static IResult WriteRecordsResult(CallerContext caller, List<CrudRecord> records, IServiceProvider? services = null) =>
        new RecordsResult(caller, services, records);

    public static IResult WriteRecordResult(CallerContext caller, CrudRecord record, IServiceProvider? services = null, int statusCode = StatusCodes.Status200OK) =>
        new RecordResult(caller, services, record, statusCode);

    public static void WriteRecordJson(Utf8JsonWriter writer, CallerContext caller, CrudRecord record, IServiceProvider? services = null)
    {
        if (record.Spec.SerializePresentedRecord)
        {
            PresentRecord(caller, record, services).WriteTo(writer);
            return;
        }
        writer.WriteStartObject();
        if (record.Id.HasValue)
            writer.WriteString(IdPropertyName, record.Id.Value);
        else
            writer.WriteNull(IdPropertyName);

        var spec = record.Spec;
        var isOwner = caller.Access.Owner;
        for (var i = 0; i < spec.Fields.Count; i++)
        {
            var f = spec.Fields[i];
            if (f.Mode == FieldMode.Hidden) continue;
            if (!isOwner && !string.IsNullOrEmpty(f.ReadPermission) && !caller.Can(f.ReadPermission))
            {
                writer.WriteNull(f.EncodedJsonName);
                continue;
            }
            WriteTypedProperty(writer, f, record.Values[i]);
        }

        for (var c = 0; c < spec.Children.Count; c++)
        {
            var child = spec.Children[c];
            writer.WriteStartArray(child.EncodedJsonName);
            var childRows = record.Children[c];
            for (var r = 0; r < childRows.Count; r++)
            {
                var row = childRows[r];
                writer.WriteStartObject();
                if (row.Id.HasValue)
                    writer.WriteString(IdPropertyName, row.Id.Value);
                else
                    writer.WriteNull(IdPropertyName);

                for (var i = 0; i < child.Fields.Count; i++)
                {
                    var cf = child.Fields[i];
                    if (cf.Mode == FieldMode.Hidden) continue;
                    if ((!isOwner && !string.IsNullOrEmpty(cf.ReadPermission) && !caller.Can(cf.ReadPermission)) ||
                        spec.Hooks.ShouldMaskChildField(caller, record, child, cf))
                    {
                        writer.WriteNull(cf.EncodedJsonName);
                        continue;
                    }
                    WriteTypedProperty(writer, cf, row.Values[i]);
                }
                spec.Hooks.WriteChildExtraProperties(child, row, writer);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        spec.Hooks.WriteExtraProperties(caller, record, writer, services);
        writer.WriteEndObject();
    }

    private static void WriteTypedProperty(Utf8JsonWriter writer, FieldSpec f, object? value)
    {
        if (value is null)
        {
            writer.WriteNull(f.EncodedJsonName);
            return;
        }

        switch (f.Kind)
        {
            case ColumnKind.Text:
                writer.WriteString(f.EncodedJsonName, (string)value);
                break;
            case ColumnKind.Bool:
                writer.WriteBoolean(f.EncodedJsonName, (bool)value);
                break;
            case ColumnKind.Uuid:
                writer.WriteString(f.EncodedJsonName, (Guid)value);
                break;
            case ColumnKind.SmallInt:
                writer.WriteNumber(f.EncodedJsonName, (short)value);
                break;
            case ColumnKind.Int:
                writer.WriteNumber(f.EncodedJsonName, (int)value);
                break;
            case ColumnKind.BigInt:
                writer.WriteNumber(f.EncodedJsonName, (long)value);
                break;
            case ColumnKind.Decimal:
            {
                var rounded = Math.Round((decimal)value, f.DecimalScale, MidpointRounding.AwayFromZero);
                var format = f.DecimalScale switch { 2 => "F2", 4 => "F4", _ => $"F{f.DecimalScale}" };
                Span<byte> number = stackalloc byte[64];
                if (!rounded.TryFormat(number, out var written, format, CultureInfo.InvariantCulture))
                    throw new InvalidOperationException("Decimal representation exceeds the output buffer.");
                writer.WriteString(f.EncodedJsonName, number[..written]);
                break;
            }
            case ColumnKind.Date:
            {
                Span<char> buf = stackalloc char[10];
                ((DateOnly)value).TryFormat(buf, out var written, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                writer.WriteString(f.EncodedJsonName, buf[..written]);
                break;
            }
            case ColumnKind.Instant:
            {
                Span<char> buf = stackalloc char[24];
                ((DateTimeOffset)value).UtcDateTime.TryFormat(buf, out var written, "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
                writer.WriteString(f.EncodedJsonName, buf[..written]);
                break;
            }
            case ColumnKind.Json:
                writer.WritePropertyName(f.EncodedJsonName);
                writer.WriteRawValue((string)value, skipInputValidation: true);
                break;
            case ColumnKind.TextList:
            {
                var items = (string[])value;
                writer.WriteStartArray(f.EncodedJsonName);
                for (var i = 0; i < items.Length; i++)
                    writer.WriteStringValue(items[i]);
                writer.WriteEndArray();
                break;
            }
            default:
                writer.WriteString(f.EncodedJsonName, value.ToString());
                break;
        }
    }
}
