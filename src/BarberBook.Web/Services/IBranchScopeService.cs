using System.Security.Claims;

namespace BarberBook.Web.Services;

public interface IBranchScopeService
{
    Task<int?> GetAssignedBranchIdAsync(ClaimsPrincipal user, CancellationToken ct = default);
    Task<int?> GetScopedBranchIdAsync(ClaimsPrincipal user, int? requestedBranchId = null, CancellationToken ct = default);
    Task<bool> CanAccessBranchAsync(ClaimsPrincipal user, int? targetBranchId, CancellationToken ct = default);
}
