using Decisao.Api.Common.Json;
using FastEndpoints;

namespace Decisao.Api.Tests.Features;

/// <summary>
/// Every request and answer of the endpoints has its JSON metadata in ApiJsonContext, made at
/// build: the API never falls back to reflection (Native AOT). A failure lists the attributes to
/// add to Common/Json/ApiJsonContext.cs.
/// </summary>
public sealed class JsonMetadataTests
{
    private static readonly HashSet<Type> Bound = [typeof(EmptyRequest), typeof(EmptyResponse), typeof(object)];

    /// <summary>The request and answer types of an endpoint, from the closed Endpoint&lt;,&gt; it derives from</summary>
    private static IEnumerable<Type> Dtos(Type endpoint)
    {
        for (var type = endpoint.BaseType; type is not null; type = type.BaseType)
        {
            if (type.IsGenericType && type.Namespace == "FastEndpoints" && type.Name.Contains("Endpoint"))
            {
                return type.GetGenericArguments();
            }
        }
        return [];
    }

    public static string Name(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } inner)
        {
            return Name(inner) + "?";
        }
        if (type.IsArray)
        {
            return Name(type.GetElementType()!) + "[]";
        }
        var name = (type.FullName ?? type.Name).Replace('+', '.');
        if (!type.IsGenericType)
        {
            return name;
        }
        return name[..name.IndexOf('`')] + "<" + string.Join(", ", type.GetGenericArguments().Select(Name)) + ">";
    }

    [Fact]
    public void EveryEndpointTypeHasItsMetadata()
    {
        var endpoints = Decisao.Api.DiscoveredTypes.All.Where(t => typeof(IEndpoint).IsAssignableFrom(t) && !t.IsAbstract).ToList();
        Assert.NotEmpty(endpoints);
        var missing = endpoints.SelectMany(Dtos)
            .Where(t => !Bound.Contains(t) && ApiJsonContext.Default.GetTypeInfo(t) is null)
            .Select(t => $"[JsonSerializable(typeof({Name(t)}))]")
            .Distinct().Order().ToList();
        Assert.True(missing.Count == 0, "Add to ApiJsonContext:\n" + string.Join("\n", missing));
    }
}
