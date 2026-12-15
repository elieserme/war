using Decisao.Api.Common.Crud;
using Decisao.Api.Domain.Entities;

namespace Decisao.Api.Features.Roles;

public sealed class ListRoles : ListEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class ExportRoles : ExportEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class CountRoles : CountEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class RoleTrash : TrashEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class GetRole : GetEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class CreateRole : CreateEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class PutRole : PutEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class DeleteRole : DeleteEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class RoleRevisions : RevisionsEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
public sealed class RestoreRole : RestoreEndpoint<RoleResource, Role, RoleRequest, RoleResponse>;
