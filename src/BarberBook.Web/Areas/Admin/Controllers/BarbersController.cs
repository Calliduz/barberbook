using BarberBook.Data;
using BarberBook.Data.Entities;
using BarberBook.Data.Enums;
using BarberBook.Web.Common;
using BarberBook.Web.Models.Admin;
using BarberBook.Web.Services;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using BarberEntity = BarberBook.Data.Entities.Barber;

namespace BarberBook.Web.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = AppRoles.Management)]
public class BarbersController : Controller
{
    private readonly BarberBookDbContext _dbContext;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IBranchScopeService _branchScopeService;
    private readonly IClock _clock;
    private readonly IWebHostEnvironment _env;
    private readonly IValidator<CreateBarberRequest> _createValidator;
    private readonly IValidator<UpdateBarberRequest> _updateValidator;
    private readonly IValidator<ResetBarberPasswordRequest> _resetPasswordValidator;

    public BarbersController(
        BarberBookDbContext dbContext,
        UserManager<ApplicationUser> userManager,
        IBranchScopeService branchScopeService,
        IClock clock,
        IWebHostEnvironment env,
        IValidator<CreateBarberRequest> createValidator,
        IValidator<UpdateBarberRequest> updateValidator,
        IValidator<ResetBarberPasswordRequest> resetPasswordValidator)
    {
        _dbContext = dbContext;
        _userManager = userManager;
        _branchScopeService = branchScopeService;
        _clock = clock;
        _env = env;
        _createValidator = createValidator;
        _updateValidator = updateValidator;
        _resetPasswordValidator = resetPasswordValidator;
    }

    [HttpGet("admin/barbers")]
    [HttpGet("api/admin/barbers")]
    public async Task<IActionResult> Index(
        [FromQuery] string? q = null,
        [FromQuery] string status = "all",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10)
    {
        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 50) pageSize = 10;

        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User);

        var query = _dbContext.Barbers
            .Include(b => b.User)
            .Include(b => b.Appointments)
            .AsQueryable();

        if (scopedBranchId.HasValue)
        {
            query = query.Where(b => b.BranchId == scopedBranchId.Value);
        }

        // Status filter
        if (status.Equals("active", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(b => b.IsActive && b.User.IsActive);
        }
        else if (status.Equals("inactive", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(b => !b.IsActive || !b.User.IsActive);
        }

        // Search query
        if (!string.IsNullOrWhiteSpace(q))
        {
            var search = q.Trim().ToLower();
            query = query.Where(b =>
                b.DisplayName.ToLower().Contains(search) ||
                b.User.FullName.ToLower().Contains(search) ||
                (b.User.Email != null && b.User.Email.ToLower().Contains(search)) ||
                (b.Specialties != null && b.Specialties.ToLower().Contains(search)));
        }

        var totalCount = await query.CountAsync();

        var branchesQuery = _dbContext.Branches.Where(br => br.IsActive);
        if (scopedBranchId.HasValue)
        {
            branchesQuery = branchesQuery.Where(br => br.Id == scopedBranchId.Value);
        }

        var branches = await branchesQuery
            .OrderBy(br => br.Name)
            .Select(br => new BranchOptionDto { Id = br.Id, Name = br.Name })
            .ToListAsync();

        var barbers = await query
            .OrderBy(b => b.DisplayName)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(b => new AdminBarberItemDto
            {
                Id = b.Id,
                UserId = b.UserId,
                FullName = b.User.FullName,
                Email = b.User.Email ?? string.Empty,
                PhoneNumber = b.User.PhoneNumber,
                DisplayName = b.DisplayName,
                Bio = b.Bio,
                PhotoUrl = b.PhotoUrl,
                Specialties = b.Specialties,
                BranchId = b.BranchId,
                BranchName = b.Branch != null ? b.Branch.Name : null,
                CommissionRate = b.CommissionRate,
                IsActive = b.IsActive && b.User.IsActive,
                CompletedAppointmentsCount = b.Appointments.Count(a => a.Status == AppointmentStatus.Completed)
            })
            .ToListAsync();

        var totalActive = scopedBranchId.HasValue
            ? await _dbContext.Barbers.CountAsync(b => b.BranchId == scopedBranchId.Value && b.IsActive && b.User.IsActive)
            : await _dbContext.Barbers.CountAsync(b => b.IsActive && b.User.IsActive);
        var totalCompletedCuts = scopedBranchId.HasValue
            ? await _dbContext.Appointments.CountAsync(a => a.Status == AppointmentStatus.Completed && (a.BranchId == scopedBranchId.Value || a.Barber.BranchId == scopedBranchId.Value))
            : await _dbContext.Appointments.CountAsync(a => a.Status == AppointmentStatus.Completed);

        var viewModel = new BarberListViewModel
        {
            Items = barbers,
            Branches = branches,
            TotalCount = totalCount,
            TotalActiveCount = totalActive,
            TotalCompletedAppointmentsCount = totalCompletedCuts,
            Page = page,
            PageSize = pageSize,
            SearchQuery = q,
            StatusFilter = status
        };

        if (IsJsonRequest())
        {
            return Ok(viewModel);
        }

        return View(viewModel);
    }

    [HttpGet("admin/barbers/{id:int}")]
    [HttpGet("api/admin/barbers/{id:int}")]
    public async Task<IActionResult> Details(int id)
    {
        var barber = await _dbContext.Barbers
            .Include(b => b.User)
            .Include(b => b.Appointments)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (barber == null)
        {
            return IsJsonRequest()
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Barber with ID {id} not found."))
                : NotFound();
        }

        if (!await _branchScopeService.CanAccessBranchAsync(User, barber.BranchId))
        {
            return IsJsonRequest()
                ? StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse("FORBIDDEN", "Branch managers can only view barbers in their assigned branch."))
                : Forbid();
        }

        var dto = new AdminBarberItemDto
        {
            Id = barber.Id,
            UserId = barber.UserId,
            FullName = barber.User.FullName,
            Email = barber.User.Email ?? string.Empty,
            DisplayName = barber.DisplayName,
            Bio = barber.Bio,
            PhotoUrl = barber.PhotoUrl,
            Specialties = barber.Specialties,
            IsActive = barber.IsActive && barber.User.IsActive,
            CompletedAppointmentsCount = barber.Appointments.Count(a => a.Status == AppointmentStatus.Completed)
        };

        if (IsJsonRequest())
        {
            return Ok(dto);
        }

        return Ok(dto);
    }

    private async Task<string?> HandlePhotoUploadAsync(IFormFile? file, string? fallbackUrl)
    {
        if (file == null || file.Length == 0)
        {
            return string.IsNullOrWhiteSpace(fallbackUrl) ? null : fallbackUrl.Trim();
        }

        // 1. Enforce maximum file size (5 MB limit to prevent disk exhaustion DoS)
        const long maxFileSize = 5 * 1024 * 1024;
        if (file.Length > maxFileSize)
        {
            return string.IsNullOrWhiteSpace(fallbackUrl) ? null : fallbackUrl.Trim();
        }

        // 2. Disallow SVG and non-raster formats to prevent Stored XSS via embedded scripts
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        var allowedExts = new[] { ".jpg", ".jpeg", ".png", ".webp" };
        if (!allowedExts.Contains(ext))
        {
            return string.IsNullOrWhiteSpace(fallbackUrl) ? null : fallbackUrl.Trim();
        }

        // 3. Verify magic bytes / file signatures to prevent disguised executables
        using (var stream = file.OpenReadStream())
        {
            var header = new byte[12];
            var bytesRead = await stream.ReadAsync(header, 0, header.Length);
            if (bytesRead < 4)
            {
                return string.IsNullOrWhiteSpace(fallbackUrl) ? null : fallbackUrl.Trim();
            }

            bool isValidHeader = false;
            // JPEG: FF D8 FF
            if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
            {
                isValidHeader = true;
            }
            // PNG: 89 50 4E 47
            else if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
            {
                isValidHeader = true;
            }
            // WEBP: RIFF....WEBP
            else if (bytesRead >= 12 &&
                     header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                     header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50)
            {
                isValidHeader = true;
            }

            if (!isValidHeader)
            {
                return string.IsNullOrWhiteSpace(fallbackUrl) ? null : fallbackUrl.Trim();
            }
        }

        var uploadsDir = Path.Combine(_env.WebRootPath, "uploads", "barbers");
        if (!Directory.Exists(uploadsDir))
        {
            Directory.CreateDirectory(uploadsDir);
        }

        var fileName = $"barber_{Guid.NewGuid():N}{ext}";
        var filePath = Path.Combine(uploadsDir, fileName);

        using (var stream = new FileStream(filePath, FileMode.Create))
        {
            await file.CopyToAsync(stream);
        }

        return $"/uploads/barbers/{fileName}";
    }

    [HttpPost("admin/barbers")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateForm([FromForm] CreateBarberRequest request, IFormFile? photoFile)
    {
        if (photoFile != null && photoFile.Length > 0)
        {
            request.PhotoUrl = await HandlePhotoUploadAsync(photoFile, request.PhotoUrl);
        }
        return await ProcessCreateAsync(request, isApi: false);
    }

    [HttpPost("api/admin/barbers")]
    public async Task<IActionResult> CreateApi([FromBody] CreateBarberRequest request)
    {
        return await ProcessCreateAsync(request, isApi: true);
    }

    private async Task<IActionResult> ProcessCreateAsync(CreateBarberRequest request, bool isApi)
    {
        // 1. FluentValidation
        var validationResult = await _createValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage);
            if (isApi || IsJsonRequest())
            {
                return BadRequest(new ApiErrorResponse("VALIDATION_ERROR", "Validation failed.", errors));
            }

            var errMsg = string.Join(" ", validationResult.Errors.Select(e => e.ErrorMessage));
            TempData["Error"] = errMsg;
            TempData["ErrorMessage"] = errMsg;
            return RedirectToAction(nameof(Index));
        }

        // 2. Duplicate Email Check
        var cleanEmail = request.Email.Trim().ToLowerInvariant();
        var existingUser = await _userManager.FindByEmailAsync(cleanEmail);
        if (existingUser != null)
        {
            if (isApi || IsJsonRequest())
            {
                return BadRequest(new ApiErrorResponse("DUPLICATE_EMAIL", $"An account with email '{cleanEmail}' already exists."));
            }

            var errMsg = $"An account with email '{cleanEmail}' already exists.";
            TempData["Error"] = errMsg;
            TempData["ErrorMessage"] = errMsg;
            return RedirectToAction(nameof(Index));
        }

        // 3. Create ApplicationUser
        var resolvedFullName = request.ResolvedFullName;
        var user = new ApplicationUser
        {
            UserName = cleanEmail,
            Email = cleanEmail,
            FullName = resolvedFullName,
            PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim(),
            Role = UserRole.Barber,
            IsActive = true,
            CreatedAt = _clock.GetCurrentInstant()
        };

        var identityResult = await _userManager.CreateAsync(user, request.Password);
        if (!identityResult.Succeeded)
        {
            var errorMsg = string.Join(" ", identityResult.Errors.Select(e => e.Description));
            if (isApi || IsJsonRequest())
            {
                return BadRequest(new ApiErrorResponse("IDENTITY_ERROR", errorMsg));
            }

            TempData["Error"] = errorMsg;
            TempData["ErrorMessage"] = errorMsg;
            return RedirectToAction(nameof(Index));
        }

        await _userManager.AddToRoleAsync(user, "Barber");

        decimal commRate = 0.50m;
        if (request.CommissionRate.HasValue)
        {
            commRate = request.CommissionRate.Value > 1 ? request.CommissionRate.Value / 100m : request.CommissionRate.Value;
        }

        // 4. Create Barber Profile
        var assignedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, request.BranchId);
        var barber = new BarberEntity
        {
            UserId = user.Id,
            DisplayName = request.DisplayName.Trim(),
            Bio = string.IsNullOrWhiteSpace(request.Bio) ? null : request.Bio.Trim(),
            PhotoUrl = string.IsNullOrWhiteSpace(request.PhotoUrl) ? null : request.PhotoUrl.Trim(),
            Specialties = string.IsNullOrWhiteSpace(request.Specialties) ? null : request.Specialties.Trim(),
            BranchId = assignedBranchId,
            CommissionRate = commRate,
            IsActive = true
        };

        _dbContext.Barbers.Add(barber);
        await _dbContext.SaveChangesAsync();

        var resultDto = new AdminBarberItemDto
        {
            Id = barber.Id,
            UserId = user.Id,
            FullName = user.FullName,
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            DisplayName = barber.DisplayName,
            Bio = barber.Bio,
            PhotoUrl = barber.PhotoUrl,
            Specialties = barber.Specialties,
            BranchId = barber.BranchId,
            CommissionRate = barber.CommissionRate,
            IsActive = true,
            CompletedAppointmentsCount = 0
        };

        if (isApi || IsJsonRequest())
        {
            return CreatedAtAction(nameof(Details), new { id = barber.Id }, resultDto);
        }

        var successMsg = $"Barber account for '{barber.DisplayName}' created successfully.";
        TempData["Success"] = successMsg;
        TempData["SuccessMessage"] = successMsg;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("admin/barbers/{id:int}/edit")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateForm(int id, [FromForm] UpdateBarberRequest request, IFormFile? photoFile)
    {
        if (photoFile != null && photoFile.Length > 0)
        {
            request.PhotoUrl = await HandlePhotoUploadAsync(photoFile, request.PhotoUrl);
        }
        return await ProcessUpdateAsync(id, request, isApi: false);
    }

    [HttpPut("api/admin/barbers/{id:int}")]
    public async Task<IActionResult> UpdateApi(int id, [FromBody] UpdateBarberRequest request)
    {
        return await ProcessUpdateAsync(id, request, isApi: true);
    }

    private async Task<IActionResult> ProcessUpdateAsync(int id, UpdateBarberRequest request, bool isApi)
    {
        // 1. FluentValidation
        var validationResult = await _updateValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage);
            if (isApi || IsJsonRequest())
            {
                return BadRequest(new ApiErrorResponse("VALIDATION_ERROR", "Validation failed.", errors));
            }

            TempData["ErrorMessage"] = string.Join(" ", validationResult.Errors.Select(e => e.ErrorMessage));
            return RedirectToAction(nameof(Index));
        }

        // 2. Find barber
        var barber = await _dbContext.Barbers
            .Include(b => b.User)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (barber == null)
        {
            return (isApi || IsJsonRequest())
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Barber with ID {id} not found."))
                : NotFound();
        }

        if (!await _branchScopeService.CanAccessBranchAsync(User, barber.BranchId))
        {
            return (isApi || IsJsonRequest())
                ? StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse("FORBIDDEN", "Branch managers can only edit barbers in their assigned branch."))
                : Forbid();
        }

        // 3. Update barber & user details
        barber.DisplayName = request.DisplayName.Trim();
        barber.Bio = string.IsNullOrWhiteSpace(request.Bio) ? null : request.Bio.Trim();
        if (!string.IsNullOrWhiteSpace(request.PhotoUrl))
        {
            barber.PhotoUrl = request.PhotoUrl.Trim();
        }
        barber.Specialties = string.IsNullOrWhiteSpace(request.Specialties) ? null : request.Specialties.Trim();
        if (User.IsBrandWide())
        {
            barber.BranchId = request.BranchId;
        }

        if (request.CommissionRate.HasValue)
        {
            barber.CommissionRate = request.CommissionRate.Value > 1 ? request.CommissionRate.Value / 100m : request.CommissionRate.Value;
        }

        barber.User.FullName = request.ResolvedFullName;
        if (request.PhoneNumber != null)
        {
            barber.User.PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
        }

        await _dbContext.SaveChangesAsync();

        var resultDto = new AdminBarberItemDto
        {
            Id = barber.Id,
            UserId = barber.UserId,
            FullName = barber.User.FullName,
            Email = barber.User.Email ?? string.Empty,
            PhoneNumber = barber.User.PhoneNumber,
            DisplayName = barber.DisplayName,
            Bio = barber.Bio,
            PhotoUrl = barber.PhotoUrl,
            Specialties = barber.Specialties,
            BranchId = barber.BranchId,
            CommissionRate = barber.CommissionRate,
            IsActive = barber.IsActive && barber.User.IsActive
        };

        if (isApi || IsJsonRequest())
        {
            return Ok(resultDto);
        }

        var updateMsg = $"Barber profile for '{barber.DisplayName}' updated successfully.";
        TempData["Success"] = updateMsg;
        TempData["SuccessMessage"] = updateMsg;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("admin/barbers/{id:int}/reset-password")]
    [HttpPost("api/admin/barbers/{id:int}/reset-password")]
    public async Task<IActionResult> ResetPassword(int id, [FromBody] ResetBarberPasswordRequest? jsonRequest, [FromForm] ResetBarberPasswordRequest? formRequest)
    {
        var request = jsonRequest ?? formRequest ?? new ResetBarberPasswordRequest();

        var validationResult = await _resetPasswordValidator.ValidateAsync(request);
        if (!validationResult.IsValid)
        {
            var errors = validationResult.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage);
            if (IsJsonRequest())
            {
                return BadRequest(new ApiErrorResponse("VALIDATION_ERROR", "Validation failed.", errors));
            }

            TempData["ErrorMessage"] = string.Join(" ", validationResult.Errors.Select(e => e.ErrorMessage));
            return RedirectToAction(nameof(Index));
        }

        var barber = await _dbContext.Barbers
            .Include(b => b.User)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (barber == null)
        {
            return IsJsonRequest()
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Barber with ID {id} not found."))
                : NotFound();
        }

        if (!await _branchScopeService.CanAccessBranchAsync(User, barber.BranchId))
        {
            return IsJsonRequest()
                ? StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse("FORBIDDEN", "Branch managers can only view barbers in their assigned branch."))
                : Forbid();
        }

        var token = await _userManager.GeneratePasswordResetTokenAsync(barber.User);
        var result = await _userManager.ResetPasswordAsync(barber.User, token, request.NewPassword);

        if (!result.Succeeded)
        {
            var errorMsg = string.Join(" ", result.Errors.Select(e => e.Description));
            if (IsJsonRequest())
            {
                return BadRequest(new ApiErrorResponse("PASSWORD_RESET_FAILED", errorMsg));
            }

            TempData["Error"] = errorMsg;
            TempData["ErrorMessage"] = errorMsg;
            return RedirectToAction(nameof(Index));
        }

        if (IsJsonRequest())
        {
            return Ok(new { success = true, message = $"Password for {barber.DisplayName} reset successfully." });
        }

        var resetMsg = $"Password for {barber.DisplayName} reset successfully.";
        TempData["Success"] = resetMsg;
        TempData["SuccessMessage"] = resetMsg;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost("admin/barbers/{id:int}/toggle-status")]
    [HttpPost("api/admin/barbers/{id:int}/toggle-status")]
    public async Task<IActionResult> ToggleStatus(int id)
    {
        var barber = await _dbContext.Barbers
            .Include(b => b.User)
            .FirstOrDefaultAsync(b => b.Id == id);

        if (barber == null)
        {
            return IsJsonRequest()
                ? NotFound(new ApiErrorResponse("NOT_FOUND", $"Barber with ID {id} not found."))
                : NotFound();
        }

        if (!await _branchScopeService.CanAccessBranchAsync(User, barber.BranchId))
        {
            return IsJsonRequest()
                ? StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse("FORBIDDEN", "Branch managers can only view barbers in their assigned branch."))
                : Forbid();
        }

        // Toggle both barber profile and user account
        var newStatus = !barber.IsActive;
        barber.IsActive = newStatus;
        barber.User.IsActive = newStatus;

        await _dbContext.SaveChangesAsync();

        var statusText = newStatus ? "activated" : "deactivated";

        if (IsJsonRequest())
        {
            return Ok(new { barberId = barber.Id, isActive = barber.IsActive, message = $"Barber {barber.DisplayName} has been {statusText}." });
        }

        var toggleMsg = $"Barber {barber.DisplayName} has been {statusText}.";
        TempData["Success"] = toggleMsg;
        TempData["SuccessMessage"] = toggleMsg;
        return RedirectToAction(nameof(Index));
    }

    private bool IsJsonRequest()
    {
        return Request.Path.StartsWithSegments("/api") ||
               Request.Headers.Accept.ToString().Contains("application/json");
    }
}
