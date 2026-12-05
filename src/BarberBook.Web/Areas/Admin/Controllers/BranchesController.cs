using BarberBook.Data;
using BarberBook.Data.Entities;
using BarberBook.Data.Enums;
using BarberBook.Web.Common;
using BarberBook.Web.Models.Admin;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;

namespace BarberBook.Web.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = AppRoles.BrandWide)]
public class BranchesController : Controller
{
    private readonly BarberBookDbContext _dbContext;
    private readonly IValidator<CreateBranchRequest> _createValidator;
    private readonly IValidator<UpdateBranchRequest> _updateValidator;
    private readonly IClock _clock;

    public BranchesController(
        BarberBookDbContext dbContext,
        IValidator<CreateBranchRequest> createValidator,
        IValidator<UpdateBranchRequest> updateValidator,
        IClock clock)
    {
        _dbContext = dbContext;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
        _clock = clock;
    }

    [HttpGet("admin/branches")]
    [HttpGet("api/admin/branches")]
    public async Task<IActionResult> Index(
        [FromQuery] string? q = null,
        [FromQuery] string status = "all",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10)
    {
        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 50) pageSize = 10;

        var query = _dbContext.Branches
            .AsNoTracking()
            .AsQueryable();

        if (status.Equals("active", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(b => b.IsActive);
        }
        else if (status.Equals("inactive", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(b => !b.IsActive);
        }

        if (!string.IsNullOrWhiteSpace(q))
        {
            var search = q.Trim().ToLower();
            query = query.Where(b =>
                b.Name.ToLower().Contains(search) ||
                b.Address.ToLower().Contains(search) ||
                (b.PhoneNumber != null && b.PhoneNumber.ToLower().Contains(search)));
        }

        var totalCount = await query.CountAsync();

        var rawBranches = await query
            .OrderBy(b => b.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var branchIds = rawBranches.Select(b => b.Id).ToList();
        var barberCounts = (await _dbContext.Barbers
            .AsNoTracking()
            .Where(bar => bar.BranchId.HasValue && branchIds.Contains(bar.BranchId.Value) && bar.IsActive)
            .Select(bar => bar.BranchId!.Value)
            .ToListAsync())
            .GroupBy(bid => bid)
            .ToDictionary(g => g.Key, g => g.Count());

        var apptCounts = (await _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.BranchId.HasValue && branchIds.Contains(a.BranchId.Value) && a.Status == AppointmentStatus.Completed)
            .Select(a => a.BranchId!.Value)
            .ToListAsync())
            .GroupBy(bid => bid)
            .ToDictionary(g => g.Key, g => g.Count());

        var branches = rawBranches.Select(b => new AdminBranchItemDto
        {
            Id = b.Id,
            Name = b.Name,
            Address = b.Address,
            PhoneNumber = b.PhoneNumber,
            OpeningTime = b.OpeningTime.ToString("HH:mm", null),
            ClosingTime = b.ClosingTime.ToString("HH:mm", null),
            IsActive = b.IsActive,
            BarbersCount = barberCounts.TryGetValue(b.Id, out var bc) ? bc : 0,
            CompletedAppointmentsCount = apptCounts.TryGetValue(b.Id, out var ac) ? ac : 0
        }).ToList();

        var viewModel = new BranchListViewModel
        {
            Items = branches,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize,
            SearchQuery = q,
            StatusFilter = status
        };

        if (IsJsonRequest())
        {
            return Ok(new
            {
                items = branches,
                totalCount = totalCount,
                page = page,
                pageSize = pageSize,
                totalPages = viewModel.TotalPages
            });
        }

        return View(viewModel);
    }

    [HttpPost("admin/branches")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create([FromForm] CreateBranchRequest request)
    {
        return await ProcessCreateAsync(request, isApi: false);
    }

    [HttpPost("api/admin/branches")]
    public async Task<IActionResult> CreateApi([FromBody] CreateBranchRequest request)
    {
        return await ProcessCreateAsync(request, isApi: true);
    }

    private async Task<IActionResult> ProcessCreateAsync(CreateBranchRequest request, bool isApi)
    {
        var validationResult = await _createValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage);
            if (isApi)
            {
                return BadRequest(new ApiErrorResponse("VALIDATION_ERROR", "Validation failed.", errors));
            }

            TempData["ErrorMessage"] = string.Join(" ", validationResult.Errors.Select(e => e.ErrorMessage));
            return Redirect("/admin/branches");
        }

        var parseOpen = LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(request.OpeningTime);
        var openTime = parseOpen.Success ? parseOpen.Value : new LocalTime(9, 0);

        var parseClose = LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(request.ClosingTime);
        var closeTime = parseClose.Success ? parseClose.Value : new LocalTime(18, 0);

        var branch = new Branch
        {
            Name = request.Name.Trim(),
            Address = request.Address.Trim(),
            PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim(),
            OpeningTime = openTime,
            ClosingTime = closeTime,
            IsActive = true,
            CreatedAt = _clock.GetCurrentInstant()
        };

        _dbContext.Branches.Add(branch);
        await _dbContext.SaveChangesAsync();

        var resultDto = new AdminBranchItemDto
        {
            Id = branch.Id,
            Name = branch.Name,
            Address = branch.Address,
            PhoneNumber = branch.PhoneNumber,
            OpeningTime = branch.OpeningTime.ToString("HH:mm", null),
            ClosingTime = branch.ClosingTime.ToString("HH:mm", null),
            IsActive = true,
            BarbersCount = 0,
            CompletedAppointmentsCount = 0
        };

        if (isApi)
        {
            return Created($"/api/admin/branches/{branch.Id}", resultDto);
        }

        TempData["SuccessMessage"] = $"Branch '{branch.Name}' created successfully.";
        return Redirect("/admin/branches");
    }

    [HttpPost("admin/branches/{id:int}/edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int id, [FromForm] UpdateBranchRequest request)
    {
        return await ProcessUpdateAsync(id, request, isApi: false);
    }

    [HttpPut("api/admin/branches/{id:int}")]
    public async Task<IActionResult> UpdateApi(int id, [FromBody] UpdateBranchRequest request)
    {
        return await ProcessUpdateAsync(id, request, isApi: true);
    }

    private async Task<IActionResult> ProcessUpdateAsync(int id, UpdateBranchRequest request, bool isApi)
    {
        var validationResult = await _updateValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage);
            if (isApi)
            {
                return BadRequest(new ApiErrorResponse("VALIDATION_ERROR", "Validation failed.", errors));
            }

            TempData["ErrorMessage"] = string.Join(" ", validationResult.Errors.Select(e => e.ErrorMessage));
            return Redirect("/admin/branches");
        }

        var branch = await _dbContext.Branches.FirstOrDefaultAsync(b => b.Id == id);
        if (branch == null)
        {
            return isApi
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Branch with ID {id} not found."))
                : NotFound();
        }

        var parseOpen = LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(request.OpeningTime);
        var openTime = parseOpen.Success ? parseOpen.Value : new LocalTime(9, 0);

        var parseClose = LocalTimePattern.CreateWithInvariantCulture("HH:mm").Parse(request.ClosingTime);
        var closeTime = parseClose.Success ? parseClose.Value : new LocalTime(18, 0);

        branch.Name = request.Name.Trim();
        branch.Address = request.Address.Trim();
        branch.PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
        branch.OpeningTime = openTime;
        branch.ClosingTime = closeTime;

        await _dbContext.SaveChangesAsync();

        var resultDto = new AdminBranchItemDto
        {
            Id = branch.Id,
            Name = branch.Name,
            Address = branch.Address,
            PhoneNumber = branch.PhoneNumber,
            OpeningTime = branch.OpeningTime.ToString("HH:mm", null),
            ClosingTime = branch.ClosingTime.ToString("HH:mm", null),
            IsActive = branch.IsActive
        };

        if (isApi)
        {
            return Ok(resultDto);
        }

        TempData["SuccessMessage"] = $"Branch '{branch.Name}' updated successfully.";
        return Redirect("/admin/branches");
    }

    [HttpPost("admin/branches/{id:int}/toggle-status")]
    [HttpPost("api/admin/branches/{id:int}/toggle-status")]
    public async Task<IActionResult> ToggleStatus(int id)
    {
        var branch = await _dbContext.Branches.FirstOrDefaultAsync(b => b.Id == id);
        if (branch == null)
        {
            return IsJsonRequest()
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Branch with ID {id} not found."))
                : NotFound();
        }

        branch.IsActive = !branch.IsActive;
        await _dbContext.SaveChangesAsync();

        var statusText = branch.IsActive ? "activated" : "deactivated";

        if (IsJsonRequest())
        {
            return Ok(new { branchId = branch.Id, isActive = branch.IsActive, message = $"Branch '{branch.Name}' has been {statusText}." });
        }

        TempData["SuccessMessage"] = $"Branch '{branch.Name}' has been {statusText}.";
        return Redirect("/admin/branches");
    }

    [HttpGet("admin/branches/{id:int}/barbers")]
    [HttpGet("api/admin/branches/{id:int}/barbers")]
    public async Task<IActionResult> GetBarbers(int id)
    {
        var branch = await _dbContext.Branches.FirstOrDefaultAsync(b => b.Id == id);
        if (branch == null)
        {
            return NotFound(new ApiErrorResponse("NOT_FOUND", $"Branch with ID {id} not found."));
        }

        var rawBarbers = await _dbContext.Barbers
            .AsNoTracking()
            .Where(b => b.IsActive)
            .OrderBy(b => b.DisplayName)
            .ToListAsync();

        var bBranchIds = rawBarbers.Where(b => b.BranchId.HasValue).Select(b => b.BranchId!.Value).Distinct().ToList();
        var allBranches = await _dbContext.Branches.AsNoTracking().Where(br => bBranchIds.Contains(br.Id)).ToDictionaryAsync(br => br.Id);

        var barbers = rawBarbers.Select(b => new BranchBarberItemDto
        {
            BarberId = b.Id,
            DisplayName = b.DisplayName,
            Specialties = b.Specialties,
            IsAssignedToThisBranch = b.BranchId == id,
            CurrentBranchName = b.BranchId.HasValue && allBranches.TryGetValue(b.BranchId.Value, out var br) ? br.Name : "Unassigned"
        }).ToList();

        return Ok(new
        {
            branchId = branch.Id,
            branchName = branch.Name,
            barbers
        });
    }

    [HttpPost("admin/branches/{id:int}/assign-barbers")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AssignBarbers(int id, [FromForm] AssignBranchBarbersRequest request)
    {
        return await ProcessAssignBarbersAsync(id, request, isApi: false);
    }

    [HttpPost("api/admin/branches/{id:int}/barbers")]
    public async Task<IActionResult> AssignBarbersApi(int id, [FromBody] AssignBranchBarbersRequest request)
    {
        return await ProcessAssignBarbersAsync(id, request, isApi: true);
    }

    private async Task<IActionResult> ProcessAssignBarbersAsync(int id, AssignBranchBarbersRequest request, bool isApi)
    {
        var branch = await _dbContext.Branches.FirstOrDefaultAsync(b => b.Id == id);
        if (branch == null)
        {
            return (isApi || IsJsonRequest())
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Branch with ID {id} not found."))
                : NotFound();
        }

        var selectedIds = request.BarberIds ?? new List<int>();

        // Find all barbers currently assigned to this branch
        var currentBranchBarbers = await _dbContext.Barbers
            .Where(b => b.BranchId == id)
            .ToListAsync();

        // Any barber currently assigned here but not in selectedIds gets unassigned
        foreach (var barber in currentBranchBarbers)
        {
            if (!selectedIds.Contains(barber.Id))
            {
                barber.BranchId = null;
            }
        }

        // Any barber in selectedIds gets assigned to this branch
        var newlyAssigned = await _dbContext.Barbers
            .Where(b => selectedIds.Contains(b.Id))
            .ToListAsync();

        foreach (var barber in newlyAssigned)
        {
            barber.BranchId = id;
        }

        await _dbContext.SaveChangesAsync();

        if (isApi)
        {
            return Ok(new
            {
                branchId = branch.Id,
                assignedCount = selectedIds.Count,
                message = $"Successfully updated barbers assigned to '{branch.Name}'."
            });
        }

        TempData["SuccessMessage"] = $"Staff arrangement updated for '{branch.Name}' ({selectedIds.Count} barbers assigned).";
        return Redirect("/admin/branches");
    }

    private bool IsJsonRequest()
    {
        var accept = Request.Headers.Accept.ToString();
        if (accept.Contains("text/html"))
        {
            return false;
        }

        var path = Request.Path.Value ?? string.Empty;
        var contentType = Request.ContentType ?? string.Empty;

        return path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ||
               path.Equals("/api", StringComparison.OrdinalIgnoreCase) ||
               accept.Contains("application/json") ||
               contentType.Contains("application/json");
    }
}
