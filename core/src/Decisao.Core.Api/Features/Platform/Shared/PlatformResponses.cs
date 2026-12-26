using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Platform;

internal static partial class PlatformShared
{
    public static IResult JsonOk(JsonObject obj) => Results.Json(obj, AppJsonContext.Default.JsonObject);
    public static IResult JsonOk(JsonArray arr) => Results.Json(arr, AppJsonContext.Default.JsonArray);
    public static IResult JsonCreated(JsonObject obj) => Results.Json(obj, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
    public static IResult JsonAccepted(JsonObject obj) => Results.Json(obj, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status202Accepted);
}
