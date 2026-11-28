using MC.Erp.Features.Identity.Entities;
using MC.Erp.Features.Identity.Repositories;

namespace MC.Erp.Features.Identity.Services;

public sealed class RoleService(IRoleRepository roleRepo, IUserRepository userRepo)
{
    private const string AdminRole = "Admin";

    public async Task<Role> CreateAsync(string name, string? description, CancellationToken ct = default)
    {
        var existing = await roleRepo.GetByNameAsync(name, ct);
        if (existing is not null)
            throw new InvalidOperationException("角色名已存在");

        var role = new Role { Name = name, Description = description };
        await roleRepo.AddAsync(role, ct);
        return role;
    }

    public async Task<Role?> UpdateAsync(Guid id, string? name, string? description, CancellationToken ct = default)
    {
        var role = await roleRepo.GetByIdAsync(id, ct);
        if (role is null)
            return null;

        if (name is not null && name != role.Name)
        {
            // Admin 是權限體系的根：改名等於把現有 token／判斷全部失效，而且可以造出第二個同名角色
            if (role.Name == AdminRole)
                throw new InvalidOperationException("系統管理員角色不可改名");
            if (name == AdminRole)
                throw new InvalidOperationException("Admin 是系統保留角色名，不可改用");
            if (await roleRepo.GetByNameAsync(name, ct) is not null)
                throw new InvalidOperationException("角色名已存在");
            role.Name = name;
        }
        if (description is not null) role.Description = description;

        await roleRepo.UpdateAsync(role, ct);
        return role;
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
    {
        var role = await roleRepo.GetByIdAsync(id, ct);
        if (role is null)
            return false;

        // 與 User.IsProtected 對稱：刪掉 Admin 角色會讓所有管理員立刻失去權限
        if (role.Name == AdminRole)
            throw new InvalidOperationException("系統管理員角色不可刪除");

        await roleRepo.DeleteAsync(role, ct);
        return true;
    }

    public Task<Role?> GetByIdAsync(Guid id, CancellationToken ct = default)
        => roleRepo.GetByIdAsync(id, ct);

    public Task<(List<Role> Items, int Total)> ListAsync(int page, int pageSize, CancellationToken ct = default)
        => roleRepo.ListAsync(page, pageSize, ct);

    public Task<List<string>> GetRoleNamesAsync(Guid userId, CancellationToken ct = default)
        => roleRepo.GetRoleNamesAsync(userId, ct);

    public async Task AssignToUserAsync(Guid userId, Guid roleId, CancellationToken ct = default)
    {
        // 先查存在：不查就寫入會產生孤兒 UserRole 列，或者撞 (UserId, RoleId) 唯一索引變成 500
        if (await userRepo.GetByIdAsync(userId, ct) is null)
            throw new InvalidOperationException("用戶不存在");
        if (await roleRepo.GetByIdAsync(roleId, ct) is null)
            throw new InvalidOperationException("角色不存在");

        // 已經指派過就當作成功（no-op），重複點按不會報錯
        if (await roleRepo.HasUserRoleAsync(userId, roleId, ct))
            return;

        await roleRepo.AssignToUserAsync(userId, roleId, ct);
    }

    public async Task RemoveFromUserAsync(Guid userId, Guid roleId, CancellationToken ct = default)
    {
        var role = await roleRepo.GetByIdAsync(roleId, ct);
        var user = await userRepo.GetByIdAsync(userId, ct);
        if (role?.Name == "Admin" && user?.IsProtected == true)
            throw new InvalidOperationException("主管理員帳號不可移除 Admin 角色");

        await roleRepo.RemoveFromUserAsync(userId, roleId, ct);
    }
}
