using System.Globalization;
using BarberBook.Data;
using BarberBook.Data.Entities;
using BarberBook.Data.Enums;
using BarberBook.Web.Common;
using BarberBook.Web.Models.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace BarberBook.Web.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = AppRoles.BrandWide)]
public class ManagersController : Controller
{
    private readonly BarberBookDbContext _dbContext;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IClock _clock;
    private readonly DateTimeZone _zone;

    public ManagersController(
        BarberBookDbContext dbContext,
        UserManager<ApplicationUser> userManager,
        IClock clock,
        DateTimeZone? zone = null)
    {
        _dbContext = dbContext;
        _userManager = userManager;
        _clock = clock;
        _zone = zone ?? DateTimeZoneProviders.Tzdb["Asia/Manila"];
    }

    [HttpGet("admin/managers")]
    [HttpGet("api/admin/managers")]
    public async Task<IActionResult> Index(
        [FromQuery] string? q = null,
        [FromQuery] string status = "all")
    {
        var query = _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Role == UserRole.Manager)
            .AsQueryable();

        if (status.Equals("active", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(u => u.IsActive);
        }
        else if (status.Equals("inactive", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(u => !u.IsActive);
        }

        var managers = await query
            .OrderBy(u => u.FullName)
            .ToListAsync();

        var branchIds = managers.Where(u => u.BranchId.HasValue).Select(u => u.BranchId!.Value).Distinct().ToList();
        var branchesMap = branchIds.Count > 0
            ? await _dbContext.Branches.AsNoTracking().Where(b => branchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id)
            : new Dictionary<int, Branch>();
        foreach (var u in managers)
        {
            if (u.BranchId.HasValue && branchesMap.TryGetValue(u.BranchId.Value, out var br)) u.Branch = br;
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            managers = managers.Where(u =>
                u.FullName.ToLowerInvariant().Contains(term) ||
                (u.Email != null && u.Email.ToLowerInvariant().Contains(term)) ||
                (u.Branch != null && u.Branch.Name.ToLowerInvariant().Contains(term))).ToList();
        }

        var items = managers.Select(u => new AdminManagerItemDto
        {
            Id = u.Id,
            FullName = u.FullName,
            Email = u.Email ?? string.Empty,
            PhoneNumber = u.PhoneNumber,
            BranchId = u.BranchId,
            BranchName = u.Branch?.Name ?? "Unassigned",
            IsActive = u.IsActive,
            CreatedAtFormatted = u.CreatedAt.InZone(_zone).ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
        }).ToList();

        var branches = await _dbContext.Branches
            .Where(b => b.IsActive)
            .OrderBy(b => b.Name)
            .Select(b => new BranchOptionDto { Id = b.Id, Name = b.Name })
            .ToListAsync();

        var model = new ManagerListViewModel
        {
            Items = items,
            Branches = branches,
            TotalCount = await _dbContext.Users.CountAsync(u => u.Role == UserRole.Manager),
            TotalActiveCount = await _dbContext.Users.CountAsync(u => u.Role == UserRole.Manager && u.IsActive),
            SearchQuery = q,
            StatusFilter = status
        };

        if (IsJsonRequest())
        {
            return Ok(model);
        }

        return View(model);
    }

    [HttpPost("admin/managers")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateForm([FromForm] CreateManagerRequest request)
    {
        return await ProcessCreateAsync(request, isApi: false);
    }

    [HttpPost("api/admin/managers")]
    public async Task<IActionResult> CreateApi([FromBody] CreateManagerRequest request)
    {
        return await ProcessCreateAsync(request, isApi: true);
    }

    private async Task<IActionResult> ProcessCreateAsync(CreateManagerRequest request, bool isApi)
    {
        if (string.IsNullOrWhiteSpace(request.FullName) || string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password) || request.BranchId <= 0)
        {
            var msg = "Full name, email, password, and assigned branch are required.";
            if (isApi || IsJsonRequest()) return BadRequest(new ApiErrorResponse("VALIDATION_ERROR", msg));
            TempData["Error"] = TempData["ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        var branch = await _dbContext.Branches.FirstOrDefaultAsync(b => b.Id == request.BranchId);
        if (branch == null)
        {
            var msg = "Selected branch was not found.";
            if (isApi || IsJsonRequest()) return BadRequest(new ApiErrorResponse("INVALID_BRANCH", msg));
            TempData["Error"] = TempData["ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        var cleanEmail = request.Email.Trim().ToLowerInvariant();
        if (await _userManager.FindByEmailAsync(cleanEmail) != null)
        {
            var msg = $"An account with email '{cleanEmail}' already exists.";
            if (isApi || IsJsonRequest()) return Conflict(new ApiErrorResponse("DUPLICATE_EMAIL", msg));
            TempData["Error"] = TempData["ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        var user = new ApplicationUser
        {
            UserName = cleanEmail,
            Email = cleanEmail,
            EmailConfirmed = true,
            FullName = request.FullName.Trim(),
            PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim(),
            Role = UserRole.Manager,
            BranchId = branch.Id,
            IsActive = true,
            CreatedAt = _clock.GetCurrentInstant()
        };

        var res = await _userManager.CreateAsync(user, request.Password);
        if (!res.Succeeded)
        {
            var err = string.Join(" ", res.Errors.Select(e => e.Description));
            if (isApi || IsJsonRequest()) return BadRequest(new ApiErrorResponse("IDENTITY_ERROR", err));
            TempData["Error"] = TempData["ErrorMessage"] = err;
            return RedirectToAction(nameof(Index));
        }

        await _userManager.AddToRoleAsync(user, AppRoles.Manager);

        var dto = new AdminManagerItemDto
        {
            Id = user.Id,
            FullName = user.FullName,
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            BranchId = branch.Id,
            BranchName = branch.Name,
            IsActive = true,
            CreatedAtFormatted = user.CreatedAt.InZone(_zone).ToString("MMM d, yyyy", CultureInfo.InvariantCulture)
        };

        if (isApi || IsJsonRequest())
        {
            return Created($"/api/admin/managers/{user.Id}", dto);
        }

        TempData["Success"] = TempData["SuccessMessage"] = $"Branch manager '{user.FullName}' assigned to {branch.Name}.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("admin/managers/{id:int}/edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateForm(int id, [FromForm] UpdateManagerRequest request)
    {
        return await ProcessUpdateAsync(id, request, isApi: false);
    }

    [HttpPut("api/admin/managers/{id:int}")]
    public async Task<IActionResult> UpdateApi(int id, [FromBody] UpdateManagerRequest request)
    {
        return await ProcessUpdateAsync(id, request, isApi: true);
    }

    private async Task<IActionResult> ProcessUpdateAsync(int id, UpdateManagerRequest request, bool isApi)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == id && u.Role == UserRole.Manager);
        if (user == null)
        {
            return (isApi || IsJsonRequest())
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Manager with ID {id} not found."))
                : NotFound();
        }

        if (string.IsNullOrWhiteSpace(request.FullName) || request.BranchId <= 0)
        {
            var msg = "Full name and assigned branch are required.";
            if (isApi || IsJsonRequest()) return BadRequest(new ApiErrorResponse("VALIDATION_ERROR", msg));
            TempData["Error"] = TempData["ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        var branch = await _dbContext.Branches.FirstOrDefaultAsync(b => b.Id == request.BranchId);
        if (branch == null)
        {
            var msg = "Selected branch was not found.";
            if (isApi || IsJsonRequest()) return BadRequest(new ApiErrorResponse("INVALID_BRANCH", msg));
            TempData["Error"] = TempData["ErrorMessage"] = msg;
            return RedirectToAction(nameof(Index));
        }

        user.FullName = request.FullName.Trim();
        user.PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
        user.BranchId = branch.Id;

        await _dbContext.SaveChangesAsync();

        if (isApi || IsJsonRequest())
        {
            return Ok(new { id = user.Id, fullName = user.FullName, branchId = branch.Id, branchName = branch.Name });
        }

        TempData["Success"] = TempData["SuccessMessage"] = $"Branch manager '{user.FullName}' updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("admin/managers/{id:int}/toggle-status")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatusForm(int id)
    {
        return await ProcessToggleStatusAsync(id, isApi: false);
    }

    [HttpPost("api/admin/managers/{id:int}/toggle-status")]
    public async Task<IActionResult> ToggleStatusApi(int id)
    {
        return await ProcessToggleStatusAsync(id, isApi: true);
    }

    private async Task<IActionResult> ProcessToggleStatusAsync(int id, bool isApi)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == id && u.Role == UserRole.Manager);
        if (user == null)
        {
            return (isApi || IsJsonRequest())
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Manager with ID {id} not found."))
                : NotFound();
        }

        user.IsActive = !user.IsActive;
        await _dbContext.SaveChangesAsync();

        var statusText = user.IsActive ? "activated" : "deactivated";
        if (isApi || IsJsonRequest())
        {
            return Ok(new { managerId = user.Id, isActive = user.IsActive, message = $"Manager '{user.FullName}' has been {statusText}." });
        }

        TempData["Success"] = TempData["SuccessMessage"] = $"Manager '{user.FullName}' has been {statusText}.";
        return RedirectToAction(nameof(Index));
    }

    private bool IsJsonRequest()
    {
        return Request.Path.StartsWithSegments("/api") ||
               Request.Headers.Accept.ToString().Contains("application/json");
    }
}
