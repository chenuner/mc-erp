using System.ComponentModel.DataAnnotations;
using MC.Erp.Common;
using MC.Erp.Common.Errors;
using MC.Erp.Common.Security;
using MC.Erp.Features.Identity.Services;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.RateLimiting;

namespace MC.Erp.Features.Identity.Endpoints;

public static class IdentityEndpoints
{
    public static void MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/identity").WithTags("Identity");
        group.AddEndpointFilter<ExceptionProblemFilter>();

        // 登錄（按客戶端 IP 限流：每分鐘 20 次，超出回 429）
        group.MapPost("/login", LoginAsync).RequireRateLimiting(LoginRateLimit.Policy);

        // 用戶管理
        group.MapGet("/users", ListUsersAsync).RequireAuthorization("admin");
        group.MapPost("/users", CreateUserAsync).RequireAuthorization("admin");
        group.MapPut("/users/{id:guid}", UpdateUserAsync).RequireAuthorization("admin");
        group.MapDelete("/users/{id:guid}", DeleteUserAsync).RequireAuthorization("admin");
        group.MapPost("/users/{id:guid}/reset-password", ResetPasswordAsync).RequireAuthorization("admin");

        // 角色管理
        group.MapGet("/roles", ListRolesAsync).RequireAuthorization();
        group.MapPost("/roles", CreateRoleAsync).RequireAuthorization("admin");
        group.MapPut("/roles/{id:guid}", UpdateRoleAsync).RequireAuthorization("admin");
        group.MapDelete("/roles/{id:guid}", DeleteRoleAsync).RequireAuthorization("admin");

        // 用戶-角色關聯
        group.MapPost("/users/{userId:guid}/roles/{roleId:guid}", AssignRoleAsync).RequireAuthorization("admin");
        group.MapDelete("/users/{userId:guid}/roles/{roleId:guid}", RemoveRoleAsync).RequireAuthorization("admin");
    }

    private static async Task<Results<Ok<LoginResponse>, UnauthorizedHttpResult>> LoginAsync(
        LoginRequest req, AuthService auth, CancellationToken ct)
    {
        var token = await auth.LoginAsync(req.Username, req.Password, ct);
        return token is null
            ? TypedResults.Unauthorized()
            : TypedResults.Ok(new LoginResponse(token));
    }

    private static async Task<Ok<PagedResult<UserDto>>> ListUsersAsync(
        UserService svc, RoleService roles, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        var (currentPage, size) = Pagination.Normalize(page, pageSize);
        var (items, total) = await svc.ListAsync(currentPage, size, ct);
        // 用戶列表要靠角色判斷「管理員帳號不可刪」，所以把角色名一併帶回前端
        var users = new List<UserDto>(items.Count);
        foreach (var u in items)
            users.Add(new UserDto(u.Id, u.Username, u.Email, u.DisplayName, u.IsActive, u.IsProtected,
                await roles.GetRoleNamesAsync(u.Id, ct)));
        return TypedResults.Ok(new PagedResult<UserDto>(users, total, currentPage, size));
    }

    private static async Task<Created<UserDto>> CreateUserAsync(
        CreateUserRequest req, UserService svc, CancellationToken ct)
    {
        var user = await svc.CreateAsync(req.Username, req.Password, req.Email, req.DisplayName, ct);
        return TypedResults.Created($"/api/identity/users/{user.Id}",
            new UserDto(user.Id, user.Username, user.Email, user.DisplayName, user.IsActive, user.IsProtected, []));
    }

    private static async Task<Results<Ok<UserDto>, NotFound>> UpdateUserAsync(
        Guid id, UpdateUserRequest req, UserService svc, RoleService roles, CancellationToken ct)
    {
        var user = await svc.UpdateAsync(id, req.Email, req.DisplayName, req.IsActive, ct);
        return user is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new UserDto(user.Id, user.Username, user.Email, user.DisplayName, user.IsActive,
                user.IsProtected, await roles.GetRoleNamesAsync(user.Id, ct)));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteUserAsync(
        Guid id, UserService svc, CancellationToken ct)
    {
        return await svc.DeleteAsync(id, ct)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();
    }

    private static async Task<Results<NoContent, NotFound>> ResetPasswordAsync(
        Guid id, ResetPasswordRequest req, UserService svc, CancellationToken ct)
    {
        return await svc.ResetPasswordAsync(id, req.NewPassword, ct)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();
    }

    private static async Task<Ok<PagedResult<RoleDto>>> ListRolesAsync(
        RoleService svc, int page = 1, int pageSize = 20, CancellationToken ct = default)
    {
        var (currentPage, size) = Pagination.Normalize(page, pageSize);
        var (items, total) = await svc.ListAsync(currentPage, size, ct);
        return TypedResults.Ok(new PagedResult<RoleDto>(
            items.Select(r => new RoleDto(r.Id, r.Name, r.Description)).ToList(),
            total, currentPage, size));
    }

    private static async Task<Created<RoleDto>> CreateRoleAsync(
        CreateRoleRequest req, RoleService svc, CancellationToken ct)
    {
        var role = await svc.CreateAsync(req.Name, req.Description, ct);
        return TypedResults.Created($"/api/identity/roles/{role.Id}",
            new RoleDto(role.Id, role.Name, role.Description));
    }

    private static async Task<Results<Ok<RoleDto>, NotFound>> UpdateRoleAsync(
        Guid id, UpdateRoleRequest req, RoleService svc, CancellationToken ct)
    {
        var role = await svc.UpdateAsync(id, req.Name, req.Description, ct);
        return role is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new RoleDto(role.Id, role.Name, role.Description));
    }

    private static async Task<Results<NoContent, NotFound>> DeleteRoleAsync(
        Guid id, RoleService svc, CancellationToken ct)
    {
        return await svc.DeleteAsync(id, ct)
            ? TypedResults.NoContent()
            : TypedResults.NotFound();
    }

    private static async Task<NoContent> AssignRoleAsync(
        Guid userId, Guid roleId, RoleService svc, CancellationToken ct)
    {
        await svc.AssignToUserAsync(userId, roleId, ct);
        return TypedResults.NoContent();
    }

    private static async Task<NoContent> RemoveRoleAsync(
        Guid userId, Guid roleId, RoleService svc, CancellationToken ct)
    {
        await svc.RemoveFromUserAsync(userId, roleId, ct);
        return TypedResults.NoContent();
    }
}

// DTOs
public sealed record LoginRequest([Required] string Username, [Required] string Password);
public sealed record LoginResponse(string Token);
public sealed record CreateUserRequest([Required] string Username, [Required, MinLength(8, ErrorMessage = "密碼至少 8 個字元")] string Password, string? Email, string? DisplayName);
public sealed record UpdateUserRequest(string? Email, string? DisplayName, bool? IsActive);
public sealed record ResetPasswordRequest([Required, MinLength(8, ErrorMessage = "密碼至少 8 個字元")] string NewPassword);
public sealed record CreateRoleRequest([Required] string Name, string? Description);
public sealed record UpdateRoleRequest(string? Name, string? Description);
public sealed record UserDto(Guid Id, string Username, string? Email, string? DisplayName, bool IsActive, bool IsProtected, List<string> Roles);
public sealed record RoleDto(Guid Id, string Name, string? Description);
