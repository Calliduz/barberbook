using System.Security.Claims;
using BarberBook.Data;
using BarberBook.Web.Common;
using Microsoft.EntityFrameworkCore;

namespace BarberBook.Web.Services;

public class BranchScopeService : IBranchScopeService
{
    private readonly BarberBookDbContext _dbContext;

    public BranchScopeService(BarberBookDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<int?> GetAssignedBranchIdAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        var userId = user.GetUserId();
        if (!userId.HasValue) return null;

        return await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId.Value)
            .Select(u => u.BranchId)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<int?> GetScopedBranchIdAsync(ClaimsPrincipal user, int? requestedBranchId = null, CancellationToken ct = default)
    {
        if (user.IsBrandWide())
        {
            return requestedBranchId.HasValue && requestedBranchId.Value > 0 ? requestedBranchId.Value : null;
        }

        if (user.IsBranchManager())
        {
            return await GetAssignedBranchIdAsync(user, ct);
        }

        return null;
    }

    public async Task<bool> CanAccessBranchAsync(ClaimsPrincipal user, int? targetBranchId, CancellationToken ct = default)
    {
        if (user.IsBrandWide())
        {
            return true;
        }

        if (user.IsBranchManager())
        {
            var assignedBranchId = await GetAssignedBranchIdAsync(user, ct);
            return assignedBranchId.HasValue && targetBranchId.HasValue && assignedBranchId.Value == targetBranchId.Value;
        }

        return false;
    }
}
