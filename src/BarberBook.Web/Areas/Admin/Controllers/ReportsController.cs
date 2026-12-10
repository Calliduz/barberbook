using System.Globalization;
using BarberBook.Data;
using BarberBook.Data.Enums;
using BarberBook.Web.Common;
using BarberBook.Web.Models.Admin;
using BarberBook.Web.Models.Reports;
using BarberBook.Web.Services;
using BarberBook.Web.Validators;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;

namespace BarberBook.Web.Areas.Admin.Controllers;

[Area("Admin")]
[Authorize(Roles = AppRoles.ManagementAndBarber)]
public class ReportsController : Controller
{
    private readonly IReportingService _reportingService;
    private readonly IBranchScopeService _branchScopeService;
    private readonly BarberBookDbContext _dbContext;
    private readonly IClock _clock;
    private readonly DateTimeZone _zone;
    private readonly IValidator<SaveDailyCashCountRequest> _cashCountValidator;

    public ReportsController(
        IReportingService reportingService,
        IBranchScopeService branchScopeService,
        BarberBookDbContext dbContext,
        IClock clock,
        DateTimeZone? zone = null,
        IValidator<SaveDailyCashCountRequest>? cashCountValidator = null)
    {
        _reportingService = reportingService;
        _branchScopeService = branchScopeService;
        _dbContext = dbContext;
        _clock = clock;
        _zone = zone ?? DateTimeZoneProviders.Tzdb["Asia/Manila"];
        _cashCountValidator = cashCountValidator ?? new SaveDailyCashCountRequestValidator();
    }

    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("admin/reports")]
    public async Task<IActionResult> Index(
        [FromQuery] string tab = "daily",
        [FromQuery] string? date = null,
        [FromQuery] string? weekDate = null,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        [FromQuery] int? barberId = null,
        [FromQuery] int? customerId = null,
        [FromQuery] string? startDate = null,
        [FromQuery] string? endDate = null,
        [FromQuery] int? branchId = null,
        [FromQuery] string? movementType = null)
    {
        var activeTab = tab.ToLowerInvariant();
        if (activeTab == "branches" && !User.IsBrandWide())
        {
            return Forbid();
        }

        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, branchId);
        var branches = await _dbContext.Branches
            .AsNoTracking()
            .Where(b => b.IsActive)
            .OrderBy(b => b.Name)
            .Select(b => new BranchOptionDto { Id = b.Id, Name = b.Name })
            .ToListAsync();

        var now = _clock.GetCurrentInstant();
        var localNow = now.InZone(_zone);
        var today = localNow.Date;

        // Parse date for daily/manifest view
        LocalDate selectedDate = today;
        if (!string.IsNullOrEmpty(date) && LocalDatePattern.Iso.Parse(date).TryGetValue(today, out var parsedDate))
        {
            selectedDate = parsedDate;
        }

        // Parse week date for weekly view (fallback to selectedDate or today)
        LocalDate selectedWeekDate = selectedDate;
        if (!string.IsNullOrEmpty(weekDate) && LocalDatePattern.Iso.Parse(weekDate).TryGetValue(today, out var parsedWDate))
        {
            selectedWeekDate = parsedWDate;
        }

        // Parse year & month for monthly and yearly views
        int selectedYear = year ?? today.Year;
        int selectedMonth = month ?? today.Month;
        if (selectedMonth < 1 || selectedMonth > 12) selectedMonth = today.Month;

        // Parse optional date range filters
        LocalDate? parsedStart = null;
        if (!string.IsNullOrEmpty(startDate) && LocalDatePattern.Iso.Parse(startDate).TryGetValue(today, out var sDate))
        {
            parsedStart = sDate;
        }

        LocalDate? parsedEnd = null;
        if (!string.IsNullOrEmpty(endDate) && LocalDatePattern.Iso.Parse(endDate).TryGetValue(today, out var eDate))
        {
            parsedEnd = eDate;
        }

        var normalizedTab = string.IsNullOrWhiteSpace(activeTab) ? "daily" : activeTab.Trim();
        if (normalizedTab is not ("daily" or "weekly" or "monthly" or "yearly" or "manifest" or "inventory" or "equipment" or "branches" or "customers" or "barbers"))
        {
            normalizedTab = "daily";
        }

        // Load dropdown lists only on tabs that render barber or customer pickers
        var barbers = normalizedTab == "barbers"
            ? await (scopedBranchId.HasValue
                    ? _dbContext.Barbers.AsNoTracking().Where(b => b.BranchId == scopedBranchId.Value)
                    : _dbContext.Barbers.AsNoTracking())
                .OrderBy(b => b.DisplayName)
                .ToListAsync()
            : new List<BarberBook.Data.Entities.Barber>();

        var customers = normalizedTab == "customers"
            ? await _dbContext.Users.AsNoTracking().Where(u => u.Role == UserRole.Customer).OrderBy(u => u.FullName).ToListAsync()
            : new List<BarberBook.Data.Entities.ApplicationUser>();

        var effectiveCustomerId = customerId ?? customers.FirstOrDefault()?.Id ?? 0;
        var effectiveBarberId = barberId.HasValue && (normalizedTab != "barbers" || barbers.Any(b => b.Id == barberId.Value))
            ? barberId.Value
            : barbers.FirstOrDefault()?.Id ?? 0;

        // Compute only the active tab's report so switch latency stays low (RP-1..RP-8)
        var dailyReport = normalizedTab == "daily"
            ? await _reportingService.GetDailySalesAsync(selectedDate, scopedBranchId)
            : new DailySalesReportDto();

        var weeklyReport = normalizedTab == "weekly"
            ? await _reportingService.GetWeeklySalesAsync(selectedWeekDate)
            : new WeeklySalesReportDto();

        var monthlyReport = normalizedTab == "monthly"
            ? await _reportingService.GetMonthlySalesAsync(selectedYear, selectedMonth, scopedBranchId)
            : new MonthlySalesReportDto();

        var yearlyReport = normalizedTab == "yearly"
            ? await _reportingService.GetYearlySalesAsync(selectedYear)
            : new YearlySalesReportDto();

        var customerReport = normalizedTab == "customers" && effectiveCustomerId > 0
            ? await _reportingService.GetCustomerTransactionsAsync(effectiveCustomerId, parsedStart, parsedEnd)
            : new CustomerTransactionsReportDto();

        var barberReport = normalizedTab == "barbers" && effectiveBarberId > 0
            ? await _reportingService.GetBarberTransactionsAsync(effectiveBarberId, parsedStart, parsedEnd)
            : new BarberTransactionsReportDto();

        // 5. End-of-Day Manifest (V1)
        var manifest = normalizedTab == "manifest"
            ? await _reportingService.GetEndOfDayManifestAsync(selectedDate, scopedBranchId)
            : new EndOfDayManifestDto();

        // 6. Inventory Report (V1)
        var inventoryReport = normalizedTab == "inventory"
            ? await _reportingService.GetInventoryReportAsync(scopedBranchId, parsedStart, parsedEnd, movementType)
            : new InventoryReportDto();

        // 7. Equipment Report (V1)
        var equipmentReport = normalizedTab == "equipment"
            ? await _reportingService.GetEquipmentReportAsync(scopedBranchId)
            : new EquipmentReportDto();

        // 8. Branch Comparison (Owner/Admin only, V1)
        var canCompare = User.IsBrandWide();
        var branchComparison = normalizedTab == "branches" && canCompare
            ? await _reportingService.GetBranchComparisonAsync(parsedStart, parsedEnd)
            : new BranchComparisonReportDto();

        var model = new AdminReportsViewModel
        {
            ActiveTab = normalizedTab,
            SelectedDateString = selectedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            SelectedDateFormatted = selectedDate.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture),
            SelectedWeekDateString = selectedWeekDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            SelectedWeekRangeFormatted = weeklyReport.WeekRangeFormatted,
            SelectedYear = selectedYear,
            SelectedMonth = selectedMonth,
            SelectedBarberId = effectiveBarberId,
            SelectedCustomerId = effectiveCustomerId,
            StartDateString = parsedStart?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            EndDateString = parsedEnd?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            MovementType = movementType,
            Branches = branches,
            SelectedBranchId = scopedBranchId,
            IsBranchLocked = User.IsBranchManager(),
            CanViewBranchComparison = canCompare,
            Barbers = barbers,
            Customers = customers,
            DailyReport = dailyReport,
            WeeklyReport = weeklyReport,
            MonthlyReport = monthlyReport,
            YearlyReport = yearlyReport,
            CustomerReport = customerReport,
            BarberReport = barberReport,
            Manifest = manifest,
            InventoryReport = inventoryReport,
            EquipmentReport = equipmentReport,
            BranchComparison = branchComparison
        };

        return View(model);
    }

    [Authorize(Roles = AppRoles.Management)]
    [HttpPost("admin/reports/manifest/cash-count")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveManifestCashCount([FromForm] SaveDailyCashCountRequest request)
    {
        var validation = await _cashCountValidator.ValidateAsync(request);
        if (!validation.IsValid)
        {
            TempData["ErrorMessage"] = string.Join(" ", validation.Errors.Select(e => e.ErrorMessage));
            return RedirectToAction(nameof(Index), new { tab = "manifest", branchId = request.BranchId });
        }

        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, request.BranchId);
        request.BranchId = scopedBranchId;

        var userId = User.GetUserId();
        var saved = await _reportingService.SaveDailyCashCountAsync(request, userId);

        TempData["SuccessMessage"] = $"Cash drawer count reconciled: {saved.FormattedActualCashCounted} counted (Variance: {saved.FormattedVariance}).";
        return RedirectToAction(nameof(Index), new
        {
            tab = "manifest",
            date = request.Date,
            branchId = scopedBranchId
        });
    }

    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("admin/reports/export")]
    public async Task<IActionResult> Export(
        [FromQuery] string tab = "daily",
        [FromQuery] string? date = null,
        [FromQuery] string? weekDate = null,
        [FromQuery] int? year = null,
        [FromQuery] int? month = null,
        [FromQuery] int? barberId = null,
        [FromQuery] int? customerId = null,
        [FromQuery] string? startDate = null,
        [FromQuery] string? endDate = null,
        [FromQuery] int? branchId = null,
        [FromQuery] string? movementType = null)
    {
        var activeTab = tab.ToLowerInvariant();
        if (activeTab == "branches" && !User.IsBrandWide())
        {
            return Forbid();
        }

        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, branchId);
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        var sb = new System.Text.StringBuilder();

        LocalDate? parsedStart = !string.IsNullOrEmpty(startDate) && LocalDatePattern.Iso.Parse(startDate).TryGetValue(localNow, out var sDate) ? sDate : null;
        LocalDate? parsedEnd = !string.IsNullOrEmpty(endDate) && LocalDatePattern.Iso.Parse(endDate).TryGetValue(localNow, out var eDate) ? eDate : null;

        if (activeTab == "weekly")
        {
            LocalDate selectedWeekDate = localNow;
            if (!string.IsNullOrEmpty(weekDate) && LocalDatePattern.Iso.Parse(weekDate).TryGetValue(localNow, out var parsedW))
            {
                selectedWeekDate = parsedW;
            }
            else if (!string.IsNullOrEmpty(date) && LocalDatePattern.Iso.Parse(date).TryGetValue(localNow, out var parsedD))
            {
                selectedWeekDate = parsedD;
            }

            var weekly = await _reportingService.GetWeeklySalesAsync(selectedWeekDate);
            sb.AppendLine("DayIndex,Date,DayOfWeek,CompletedCount,ServiceSales,ProductSales,GrandTotal");
            foreach (var item in weekly.DailyTotals)
            {
                sb.AppendLine($"{item.DayIndex},\"{item.DateFormatted}\",\"{item.DayOfWeek}\",{item.CompletedCount},{item.ServiceSales:F2},{item.ProductSales:F2},{item.GrandTotal:F2}");
            }
            sb.AppendLine($"\"TOTAL\",\"{weekly.WeekRangeFormatted}\",\"Week\",{weekly.CompletedCount},{weekly.TotalSales:F2},{weekly.ProductSales:F2},{weekly.GrandTotal:F2}");

            var bytes = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
            return File(bytes, "text/csv", $"weekly-sales-{weekly.WeekStartDate:yyyy-MM-dd}-to-{weekly.WeekEndDate:yyyy-MM-dd}.csv");
        }
        else if (activeTab == "yearly")
        {
            int selectedYear = year ?? localNow.Year;
            var yearly = await _reportingService.GetYearlySalesAsync(selectedYear);

            sb.AppendLine("Month,MonthName,CompletedCount,ServiceSales,ProductSales,GrandTotal");
            foreach (var item in yearly.MonthlyTotals)
            {
                sb.AppendLine($"{item.Month},\"{item.MonthName}\",{item.CompletedCount},{item.ServiceSales:F2},{item.ProductSales:F2},{item.GrandTotal:F2}");
            }
            sb.AppendLine($"\"TOTAL\",\"{yearly.Year}\",{yearly.CompletedCount},{yearly.TotalSales:F2},{yearly.ProductSales:F2},{yearly.GrandTotal:F2}");

            var bytes = System.Text.Encoding.UTF8.GetBytes(sb.ToString());
            return File(bytes, "text/csv", $"yearly-sales-{selectedYear}.csv");
        }
        else if (activeTab == "monthly")
        {
            int selectedYear = year ?? localNow.Year;
            int selectedMonth = month ?? localNow.Month;
            var monthly = await _reportingService.GetMonthlySalesAsync(selectedYear, selectedMonth, scopedBranchId);

            sb.AppendLine("Date,CompletedCount,ServiceSales,ProductSales,GrandTotal");
            foreach (var item in monthly.DailyTotals)
            {
                sb.AppendLine($"\"{item.DateFormatted}\",{item.CompletedCount},{item.ServiceSales:F2},{item.ProductSales:F2},{item.GrandTotal:F2}");
            }
            sb.AppendLine($"\"TOTAL\",{monthly.CompletedCount},{monthly.TotalSales:F2},{monthly.ProductSales:F2},{monthly.GrandTotal:F2}");

            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"monthly-sales-{selectedYear}-{selectedMonth:D2}.csv");
        }
        else if (activeTab == "manifest")
        {
            var selectedDate = !string.IsNullOrEmpty(date) && LocalDatePattern.Iso.Parse(date).TryGetValue(localNow, out var pd) ? pd : localNow;
            var manifest = await _reportingService.GetEndOfDayManifestAsync(selectedDate, scopedBranchId);

            sb.AppendLine("Section,Label,Count,Amount");
            sb.AppendLine($"Summary,Services,{manifest.CompletedServicesCount},{manifest.ServiceRevenue:F2}");
            sb.AppendLine($"Summary,Products,{manifest.ProductSalesCount},{manifest.ProductRevenue:F2}");
            sb.AppendLine($"Summary,Discounts,,{manifest.TotalDiscounts:F2}");
            sb.AppendLine($"Summary,GrandTotal,,{manifest.GrandTotal:F2}");
            sb.AppendLine($"CashReconciliation,ExpectedCash,,{manifest.CashReconciliation.ExpectedCash:F2}");
            sb.AppendLine($"CashReconciliation,ActualCounted,,{manifest.CashReconciliation.ActualCashCounted:F2}");
            sb.AppendLine($"CashReconciliation,Variance,,{manifest.CashReconciliation.Variance:F2}");
            foreach (var pm in manifest.PaymentBreakdown)
            {
                sb.AppendLine($"PaymentMethod,\"{pm.Method.Replace("\"", "\"\"")}\",{pm.TransactionCount},{pm.TotalAmount:F2}");
            }

            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"eod-manifest-{selectedDate:yyyy-MM-dd}.csv");
        }
        else if (activeTab == "inventory")
        {
            var inv = await _reportingService.GetInventoryReportAsync(scopedBranchId, parsedStart, parsedEnd, movementType);
            sb.AppendLine("SKU,Product,Category,CurrentStock,ReorderLevel,Status,CostValue,RetailValue");
            foreach (var row in inv.StockSummary)
            {
                sb.AppendLine($"\"{row.Sku}\",\"{row.Name.Replace("\"", "\"\"")}\",\"{row.Category.Replace("\"", "\"\"")}\",{row.CurrentStock},{row.ReorderLevel},\"{(row.IsLowStock ? "Low Stock" : "Healthy")}\",{row.CostValue:F2},{row.RetailValue:F2}");
            }
            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"inventory-report-{localNow:yyyy-MM-dd}.csv");
        }
        else if (activeTab == "equipment")
        {
            var eq = await _reportingService.GetEquipmentReportAsync(scopedBranchId);
            sb.AppendLine("AssetTag,Name,Category,Branch,Condition,Status,AssignedBarber,NextCheckDue,Flags");
            foreach (var row in eq.FlaggedItems)
            {
                sb.AppendLine($"\"{row.AssetTag}\",\"{row.Name.Replace("\"", "\"\"")}\",\"{row.Category.Replace("\"", "\"\"")}\",\"{row.BranchName.Replace("\"", "\"\"")}\",\"{row.Condition}\",\"{row.Status}\",\"{(row.AssignedBarber ?? "Unassigned").Replace("\"", "\"\"")}\",\"{row.NextCheckDue ?? "-"}\",\"{row.FlagSummary.Replace("\"", "\"\"")}\"");
            }
            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"equipment-report-{localNow:yyyy-MM-dd}.csv");
        }
        else if (activeTab == "branches")
        {
            var comp = await _reportingService.GetBranchComparisonAsync(parsedStart, parsedEnd);
            sb.AppendLine("Branch,CompletedBookings,ServiceRevenue,ProductRevenue,GrandTotal,ActiveBarbers,LowStockItems,FlaggedEquipment");
            foreach (var b in comp.Branches)
            {
                sb.AppendLine($"\"{b.BranchName.Replace("\"", "\"\"")}\",{b.CompletedBookings},{b.ServiceRevenue:F2},{b.ProductRevenue:F2},{b.GrandTotal:F2},{b.ActiveBarbersCount},{b.LowStockCount},{b.FlaggedEquipmentCount}");
            }
            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"branch-comparison-{localNow:yyyy-MM-dd}.csv");
        }
        else
        {
            LocalDate selectedDate = localNow;
            if (!string.IsNullOrEmpty(date) && LocalDatePattern.Iso.Parse(date).TryGetValue(localNow, out var parsedDate))
            {
                selectedDate = parsedDate;
            }

            var daily = await _reportingService.GetDailySalesAsync(selectedDate, scopedBranchId);
            sb.AppendLine("No,Time,Customer,Barber,Service,Amount");
            foreach (var item in daily.Items)
            {
                sb.AppendLine($"{item.No},\"{item.Time}\",\"{item.Customer.Replace("\"", "\"\"")}\",\"{item.Barber.Replace("\"", "\"\"")}\",\"{item.Service.Replace("\"", "\"\"")}\",{item.Amount:F2}");
            }
            sb.AppendLine($",,,,\"Service Total\",{daily.TotalSales:F2}");
            sb.AppendLine($",,,,\"Product Total\",{daily.ProductSales.Total:F2}");
            sb.AppendLine($",,,,\"Grand Total\",{daily.GrandTotal:F2}");

            return File(System.Text.Encoding.UTF8.GetBytes(sb.ToString()), "text/csv", $"daily-sales-{selectedDate:yyyy-MM-dd}.csv");
        }
    }

    #region REST API Endpoints

    /// <summary>
    /// RP-1: REST API endpoint for Daily Sales report
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("api/admin/reports/daily")]
    [HttpGet("api/reports/daily")]
    public async Task<IActionResult> ApiDailySales([FromQuery] string? date = null, [FromQuery] int? branchId = null)
    {
        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, branchId);
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        var targetDate = localNow;
        if (!string.IsNullOrEmpty(date) && LocalDatePattern.Iso.Parse(date).TryGetValue(localNow, out var parsed))
        {
            targetDate = parsed;
        }

        var report = await _reportingService.GetDailySalesAsync(targetDate, scopedBranchId);
        return Ok(report);
    }

    /// <summary>
    /// RP-2: REST API endpoint for Monthly Sales report
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("api/admin/reports/monthly")]
    [HttpGet("api/reports/monthly")]
    public async Task<IActionResult> ApiMonthlySales([FromQuery] int? year = null, [FromQuery] int? month = null, [FromQuery] int? branchId = null)
    {
        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, branchId);
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        int targetYear = year ?? localNow.Year;
        int targetMonth = month ?? localNow.Month;
        if (targetMonth < 1 || targetMonth > 12) targetMonth = localNow.Month;

        var report = await _reportingService.GetMonthlySalesAsync(targetYear, targetMonth, scopedBranchId);
        return Ok(report);
    }

    /// <summary>
    /// RP-5 (V1): REST API endpoint for End-of-Day Sales Manifest
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("api/admin/reports/manifest")]
    public async Task<IActionResult> ApiEndOfDayManifest([FromQuery] string? date = null, [FromQuery] int? branchId = null)
    {
        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, branchId);
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        var targetDate = !string.IsNullOrEmpty(date) && LocalDatePattern.Iso.Parse(date).TryGetValue(localNow, out var parsed)
            ? parsed
            : localNow;

        var report = await _reportingService.GetEndOfDayManifestAsync(targetDate, scopedBranchId);
        return Ok(report);
    }

    /// <summary>
    /// RP-5 (V1): REST API endpoint for saving manual cash count reconciliation
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpPost("api/admin/reports/manifest/cash-count")]
    public async Task<IActionResult> ApiSaveCashCount([FromBody] SaveDailyCashCountRequest request)
    {
        if (request == null)
        {
            return BadRequest(new ApiErrorResponse("BAD_REQUEST", "Request body is required."));
        }

        var validation = await _cashCountValidator.ValidateAsync(request);
        if (!validation.IsValid)
        {
            var errors = validation.Errors.ToDictionary(e => e.PropertyName, e => e.ErrorMessage);
            return BadRequest(new ApiErrorResponse("VALIDATION_ERROR", "Validation failed.", errors));
        }

        request.BranchId = await _branchScopeService.GetScopedBranchIdAsync(User, request.BranchId);
        var saved = await _reportingService.SaveDailyCashCountAsync(request, User.GetUserId());
        return Ok(saved);
    }

    /// <summary>
    /// RP-6 (V1): REST API endpoint for Inventory Movement & Low-Stock Report
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("api/admin/reports/inventory")]
    public async Task<IActionResult> ApiInventoryReport(
        [FromQuery] int? branchId = null,
        [FromQuery] string? startDate = null,
        [FromQuery] string? endDate = null,
        [FromQuery] string? movementType = null)
    {
        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, branchId);
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        LocalDate? sDate = !string.IsNullOrEmpty(startDate) && LocalDatePattern.Iso.Parse(startDate).TryGetValue(localNow, out var ps) ? ps : null;
        LocalDate? eDate = !string.IsNullOrEmpty(endDate) && LocalDatePattern.Iso.Parse(endDate).TryGetValue(localNow, out var pe) ? pe : null;

        var report = await _reportingService.GetInventoryReportAsync(scopedBranchId, sDate, eDate, movementType);
        return Ok(report);
    }

    /// <summary>
    /// RP-7 (V1): REST API endpoint for Equipment Status & Maintenance Report
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("api/admin/reports/equipment")]
    public async Task<IActionResult> ApiEquipmentReport([FromQuery] int? branchId = null)
    {
        var scopedBranchId = await _branchScopeService.GetScopedBranchIdAsync(User, branchId);
        var report = await _reportingService.GetEquipmentReportAsync(scopedBranchId);
        return Ok(report);
    }

    /// <summary>
    /// RP-8 (V1): REST API endpoint for Consolidated Branch Comparison (Owner/Admin only)
    /// </summary>
    [Authorize(Roles = AppRoles.BrandWide)]
    [HttpGet("api/admin/reports/branch-comparison")]
    public async Task<IActionResult> ApiBranchComparison([FromQuery] string? startDate = null, [FromQuery] string? endDate = null)
    {
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        LocalDate? sDate = !string.IsNullOrEmpty(startDate) && LocalDatePattern.Iso.Parse(startDate).TryGetValue(localNow, out var ps) ? ps : null;
        LocalDate? eDate = !string.IsNullOrEmpty(endDate) && LocalDatePattern.Iso.Parse(endDate).TryGetValue(localNow, out var pe) ? pe : null;

        var report = await _reportingService.GetBranchComparisonAsync(sDate, eDate);
        return Ok(report);
    }

    /// <summary>
    /// REST API endpoint for Weekly Sales report
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("api/admin/reports/weekly")]
    [HttpGet("api/reports/weekly")]
    public async Task<IActionResult> ApiWeeklySales([FromQuery] string? date = null, [FromQuery] string? weekDate = null)
    {
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        var targetDate = localNow;
        var dateParam = weekDate ?? date;
        if (!string.IsNullOrEmpty(dateParam) && LocalDatePattern.Iso.Parse(dateParam).TryGetValue(localNow, out var parsed))
        {
            targetDate = parsed;
        }

        var report = await _reportingService.GetWeeklySalesAsync(targetDate);
        return Ok(report);
    }

    /// <summary>
    /// REST API endpoint for Yearly Sales report
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("api/admin/reports/yearly")]
    [HttpGet("api/reports/yearly")]
    public async Task<IActionResult> ApiYearlySales([FromQuery] int? year = null)
    {
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        int targetYear = year ?? localNow.Year;

        var report = await _reportingService.GetYearlySalesAsync(targetYear);
        return Ok(report);
    }

    /// <summary>
    /// RP-3: REST API endpoint for Customer Transactions
    /// </summary>
    [Authorize(Roles = AppRoles.Management)]
    [HttpGet("api/admin/reports/customers/{customerId:int}")]
    [HttpGet("api/reports/customers/{customerId:int}")]
    public async Task<IActionResult> ApiCustomerTransactions(
        int customerId,
        [FromQuery] string? startDate = null,
        [FromQuery] string? endDate = null)
    {
        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        LocalDate? sDate = null;
        if (!string.IsNullOrEmpty(startDate) && LocalDatePattern.Iso.Parse(startDate).TryGetValue(localNow, out var parsedStart))
        {
            sDate = parsedStart;
        }

        LocalDate? eDate = null;
        if (!string.IsNullOrEmpty(endDate) && LocalDatePattern.Iso.Parse(endDate).TryGetValue(localNow, out var parsedEnd))
        {
            eDate = parsedEnd;
        }

        var report = await _reportingService.GetCustomerTransactionsAsync(customerId, sDate, eDate);
        return Ok(report);
    }

    /// <summary>
    /// RP-4, BF-5: REST API endpoint for Barber Transactions.
    /// Admins/Owners/Managers can read transactions (scoped for Managers); barbers can read only their own.
    /// </summary>
    [Authorize(Roles = AppRoles.ManagementAndBarber)]
    [HttpGet("api/admin/reports/barbers/{barberId:int}")]
    [HttpGet("api/reports/barbers/{barberId:int}")]
    public async Task<IActionResult> ApiBarberTransactions(
        int barberId,
        [FromQuery] string? startDate = null,
        [FromQuery] string? endDate = null)
    {
        var barber = await _dbContext.Barbers.FirstOrDefaultAsync(b => b.Id == barberId);

        if (User.IsInRole("Barber"))
        {
            var userId = User.GetUserId();
            if (barber == null || barber.UserId != userId)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse("FORBIDDEN", "A barber can read only their own transactions."));
            }
        }
        else if (barber != null && !await _branchScopeService.CanAccessBranchAsync(User, barber.BranchId))
        {
            return StatusCode(StatusCodes.Status403Forbidden, new ApiErrorResponse("FORBIDDEN_BRANCH", "Managers can read only barbers in their assigned branch."));
        }

        var localNow = _clock.GetCurrentInstant().InZone(_zone).Date;
        LocalDate? sDate = null;
        if (!string.IsNullOrEmpty(startDate) && LocalDatePattern.Iso.Parse(startDate).TryGetValue(localNow, out var parsedStart))
        {
            sDate = parsedStart;
        }

        LocalDate? eDate = null;
        if (!string.IsNullOrEmpty(endDate) && LocalDatePattern.Iso.Parse(endDate).TryGetValue(localNow, out var parsedEnd))
        {
            eDate = parsedEnd;
        }

        var report = await _reportingService.GetBarberTransactionsAsync(barberId, sDate, eDate);
        return Ok(report);
    }

    #endregion
}

public class AdminReportsViewModel
{
    public string ActiveTab { get; set; } = "daily";
    public string SelectedDateString { get; set; } = string.Empty;
    public string SelectedDateFormatted { get; set; } = string.Empty;
    public string SelectedWeekDateString { get; set; } = string.Empty;
    public string SelectedWeekRangeFormatted { get; set; } = string.Empty;
    public int SelectedYear { get; set; }
    public int SelectedMonth { get; set; }
    public int SelectedBarberId { get; set; }
    public int SelectedCustomerId { get; set; }
    public string? StartDateString { get; set; }
    public string? EndDateString { get; set; }
    public string? MovementType { get; set; }

    public List<BranchOptionDto> Branches { get; set; } = new();
    public int? SelectedBranchId { get; set; }
    public bool IsBranchLocked { get; set; }
    public bool CanViewBranchComparison { get; set; }

    public List<BarberBook.Data.Entities.Barber> Barbers { get; set; } = new();
    public List<BarberBook.Data.Entities.ApplicationUser> Customers { get; set; } = new();

    public DailySalesReportDto DailyReport { get; set; } = new();
    public WeeklySalesReportDto WeeklyReport { get; set; } = new();
    public MonthlySalesReportDto MonthlyReport { get; set; } = new();
    public YearlySalesReportDto YearlyReport { get; set; } = new();
    public CustomerTransactionsReportDto CustomerReport { get; set; } = new();
    public BarberTransactionsReportDto BarberReport { get; set; } = new();

    public EndOfDayManifestDto Manifest { get; set; } = new();
    public InventoryReportDto InventoryReport { get; set; } = new();
    public EquipmentReportDto EquipmentReport { get; set; } = new();
    public BranchComparisonReportDto BranchComparison { get; set; } = new();
}
