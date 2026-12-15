using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Brands;

public sealed class ListBrands : ListEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class ExportBrands : ExportEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class CountBrands : CountEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class BrandTrash : TrashEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class GetBrand : GetEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class CreateBrand : CreateEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class PutBrand : PutEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class DeleteBrand : DeleteEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class BrandRevisions : RevisionsEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
public sealed class RestoreBrand : RestoreEndpoint<BrandResource, Brand, BrandRequest, BrandResponse>;
