using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Colors;

// The routes of the generic CRUD for /v1/colors
public sealed class ListColors : ListEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class ExportColors : ExportEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class CountColors : CountEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class ColorTrash : TrashEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class GetColor : GetEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class CreateColor : CreateEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class PutColor : PutEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class DeleteColor : DeleteEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class ColorRevisions : RevisionsEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
public sealed class RestoreColor : RestoreEndpoint<ColorResource, Color, ColorRequest, ColorResponse>;
