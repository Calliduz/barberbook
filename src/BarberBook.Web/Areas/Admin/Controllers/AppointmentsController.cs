using BarberBook.Data;
using BarberBook.Web.Common;
using BarberBook.Web.Models.Admin;
using BarberBook.Web.Models.Customer;
using BarberBook.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NodaTime;

namespace BarberBook.Web.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = AppRoles.Management)]
public class AppointmentsController : Controller
{
    private readonly BarberBookDbContext _dbContext;
    private readonly IBranchScopeService _branchScopeService;
    private readonly IClock _clock;
    private readonly DateTimeZone _zone;

    public AppointmentsController(
        BarberBookDbContext dbContext,
        IBranchScopeService branchScopeService,
        IClock clock,
        DateTimeZone? zone = null)
    {
        _dbContext = dbContext;
        _branchScopeService = branchScopeService;
        _clock = clock;
        _zone = zone ?? DateTimeZoneProviders.Tzdb["Asia/Manila"];
    }

    [HttpGet("admin/appointments")]
    public async Task<IActionResult> Index(
        [FromQuery] string? view,
        [FromQuery] string? status,
        CancellationToken cancellationToken)
    {
        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, null, cancellationToken);

        var rawServices = await _dbContext.Services
            .AsNoTracking()
            .Where(s => s.IsActive)
            .OrderBy(s => s.Name)
            .ToListAsync(cancellationToken);

        var services = rawServices
            .Select(s => new PublicServiceDto
            {
                Id = s.Id,
                Name = s.Name,
                Category = s.Category,
                Description = s.Description,
                Price = s.Price,
                FormattedPrice = FormattingHelpers.FormatPeso(s.Price),
                DurationMinutes = s.DurationMinutes
            })
            .ToList();

        var activeUserIds = await _dbContext.Users.AsNoTracking().Where(u => u.IsActive).Select(u => u.Id).ToListAsync(cancellationToken);
        var barbersQuery = _dbContext.Barbers
            .AsNoTracking()
            .Where(b => b.IsActive && activeUserIds.Contains(b.UserId));
        if (scopedBranchId.HasValue)
        {
            barbersQuery = barbersQuery.Where(b => b.BranchId == scopedBranchId.Value);
        }

        var barbers = await barbersQuery
            .OrderBy(b => b.DisplayName)
            .Select(b => new PublicBarberDto
            {
                Id = b.Id,
                DisplayName = b.DisplayName,
                Bio = b.Bio,
                PhotoUrl = b.PhotoUrl,
                Specialties = b.Specialties,
                BranchId = b.BranchId
            })
            .ToListAsync(cancellationToken);

        var branchesQuery = _dbContext.Branches.Where(br => br.IsActive);
        if (scopedBranchId.HasValue)
        {
            branchesQuery = branchesQuery.Where(br => br.Id == scopedBranchId.Value);
        }

        var branches = await branchesQuery
            .OrderBy(br => br.Name)
            .Select(br => new AdminBranchItemDto
            {
                Id = br.Id,
                Name = br.Name,
                Address = br.Address,
                PhoneNumber = br.PhoneNumber,
                IsActive = br.IsActive
            })
            .ToListAsync(cancellationToken);

        var rawProducts = await _dbContext.Products
            .Where(p => p.IsActive)
            .OrderBy(p => p.Name)
            .ToListAsync(cancellationToken);

        var products = rawProducts
            .Select(p => new AdminRetailProductDto
            {
                Id = p.Id,
                Name = p.Name,
                Price = p.SellPrice,
                FormattedPrice = FormattingHelpers.FormatPeso(p.SellPrice)
            })
            .ToList();

        var todayInManila = _clock.GetCurrentInstant().InZone(_zone).Date;
        var todayStr = todayInManila.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        var model = new AdminAppointmentsViewModel
        {
            Services = services,
            Barbers = barbers,
            Branches = branches,
            Products = products,
            TodayDateString = todayStr,
            InitialView = string.Equals(view, "day", StringComparison.OrdinalIgnoreCase) ? "day" :
                          string.Equals(view, "week", StringComparison.OrdinalIgnoreCase) ? "week" : "list",
            InitialStatus = status?.ToLowerInvariant()
        };

        return View(model);
    }

    [HttpGet("admin/history")]
    [HttpGet("admin/appointments/history")]
    public async Task<IActionResult> History(CancellationToken cancellationToken)
    {
        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, null, cancellationToken);

        var rawServices = await _dbContext.Services
            .AsNoTracking()
            .OrderBy(s => s.Name)
            .ToListAsync(cancellationToken);

        var services = rawServices
            .Select(s => new PublicServiceDto
            {
                Id = s.Id,
                Name = s.Name,
                Category = s.Category,
                Description = s.Description,
                Price = s.Price,
                FormattedPrice = FormattingHelpers.FormatPeso(s.Price),
                DurationMinutes = s.DurationMinutes
            })
            .ToList();

        var barbersQuery = _dbContext.Barbers.AsQueryable();
        if (scopedBranchId.HasValue)
        {
            barbersQuery = barbersQuery.Where(b => b.BranchId == scopedBranchId.Value);
        }

        var barbers = await barbersQuery
            .OrderBy(b => b.DisplayName)
            .Select(b => new PublicBarberDto
            {
                Id = b.Id,
                DisplayName = b.DisplayName,
                Bio = b.Bio,
                PhotoUrl = b.PhotoUrl,
                Specialties = b.Specialties,
                BranchId = b.BranchId
            })
            .ToListAsync(cancellationToken);

        var todayInManila = _clock.GetCurrentInstant().InZone(_zone).Date;
        var todayStr = todayInManila.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        var branchesQuery = _dbContext.Branches.Where(br => br.IsActive);
        if (scopedBranchId.HasValue)
        {
            branchesQuery = branchesQuery.Where(br => br.Id == scopedBranchId.Value);
        }

        var branches = await branchesQuery
            .OrderBy(br => br.Name)
            .Select(br => new AdminBranchItemDto
            {
                Id = br.Id,
                Name = br.Name,
                Address = br.Address,
                PhoneNumber = br.PhoneNumber,
                IsActive = br.IsActive
            })
            .ToListAsync(cancellationToken);

        var model = new AdminAppointmentsViewModel
        {
            Services = services,
            Barbers = barbers,
            Branches = branches,
            TodayDateString = todayStr,
            InitialView = "list"
        };

        return View(model);
    }
}

