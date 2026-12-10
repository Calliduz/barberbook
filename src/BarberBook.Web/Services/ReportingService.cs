using System.Globalization;
using BarberBook.Data;
using BarberBook.Data.Entities;
using BarberBook.Data.Enums;
using BarberBook.Data.Extensions;
using BarberBook.Web.Common;
using BarberBook.Web.Models.Reports;
using Microsoft.EntityFrameworkCore;
using NodaTime;
using NodaTime.Text;

namespace BarberBook.Web.Services;

public class ReportingService : IReportingService
{
    private readonly BarberBookDbContext _dbContext;
    private readonly DateTimeZone _zone;
    private readonly IClock _clock;

    public ReportingService(BarberBookDbContext dbContext, DateTimeZone? zone = null, IClock? clock = null)
    {
        _dbContext = dbContext;
        _zone = zone ?? DateTimeZoneProviders.Tzdb["Asia/Manila"];
        _clock = clock ?? SystemClock.Instance;
    }

    private async Task<string> ResolveBranchNameAsync(int? branchId, CancellationToken ct)
    {
        if (!branchId.HasValue) return "All Branches";
        return await _dbContext.Branches
            .AsNoTracking()
            .Where(b => b.Id == branchId.Value)
            .Select(b => b.Name)
            .FirstOrDefaultAsync(ct) ?? "Branch";
    }

    /// <inheritdoc />
    public async Task<DailySalesReportDto> GetDailySalesAsync(LocalDate date, int? branchId = null, CancellationToken ct = default)
    {
        // Scheduled date in Asia/Manila (BR-11)
        var dayStartUtc = date.AtStartOfDayInZone(_zone).ToInstant();
        var nextDayStartUtc = date.PlusDays(1).AtStartOfDayInZone(_zone).ToInstant();
        var branchName = branchId.HasValue ? await ResolveBranchNameAsync(branchId, ct) : null;

        // Rule BR-07: Only appointments with status "completed" count in sales
        // Rule BR-08: Amount taken from appointment's price snapshot
        var appointments = await _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Completed &&
                        a.StartsAt >= dayStartUtc &&
                        a.StartsAt < nextDayStartUtc)
            .OrderBy(a => a.StartsAt)
            .ToListAsync(ct);
        await _dbContext.HydrateAppointmentsAsync(appointments, includeCustomer: true, includeBarber: true, includeService: false, ct: ct);

        if (branchId.HasValue)
        {
            appointments = appointments
                .Where(a => a.BranchId == branchId.Value || a.Barber?.BranchId == branchId.Value)
                .ToList();
        }

        int counter = 1;
        var items = appointments.Select(a =>
        {
            var zonedTime = a.StartsAt.InZone(_zone);
            return new DailySalesLineItemDto
            {
                No = counter++,
                AppointmentId = a.Id,
                ReferenceCode = a.ReferenceCode,
                Time = zonedTime.ToString("h:mm tt", CultureInfo.InvariantCulture),
                Customer = a.Customer?.FullName ?? "Walk-in Guest",
                Barber = a.Barber?.DisplayName ?? "Staff",
                Service = a.ServiceName,
                Amount = a.Price,
                FormattedAmount = FormattingHelpers.FormatPeso(a.Price)
            };
        }).ToList();

        var totalSales = items.Sum(i => i.Amount);

        var byService = appointments
            .GroupBy(a => a.ServiceName)
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Count(),
                TotalSales = g.Sum(a => a.Price),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        var byBarber = appointments
            .GroupBy(a => a.Barber?.DisplayName ?? "Staff")
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Count(),
                TotalSales = g.Sum(a => a.Price),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        // HW-2, INV-06: Query non-voided product sales on that day in Asia/Manila
        var daySalesQuery = _dbContext.ProductSales
            .AsNoTracking()
            .Where(s => !s.IsVoided && s.SoldAt >= dayStartUtc && s.SoldAt < nextDayStartUtc);

        if (branchId.HasValue)
        {
            daySalesQuery = daySalesQuery.Where(s => s.BranchId == branchId.Value);
        }

        var daySales = await daySalesQuery.ToListAsync(ct);
        await _dbContext.HydrateProductSalesAsync(daySales, ct);

        var productSalesItems = daySales.SelectMany(s => s.Items).ToList();
        var productSalesTotal = daySales.Sum(s => s.TotalAmount);

        var productSalesPerProduct = productSalesItems
            .GroupBy(i => i.ProductName)
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Sum(x => x.Quantity),
                TotalSales = g.Sum(x => x.LineTotal),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(x => x.LineTotal))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        var grandTotal = totalSales + productSalesTotal;

        // Unified sales journal containing both completed services and settled retail counter sales
        var combinedJournal = new List<DailySalesLineItemDto>(items);
        foreach (var sale in daySales)
        {
            var saleTime = sale.SoldAt.InZone(_zone).ToString("h:mm tt", CultureInfo.InvariantCulture);
            var customerName = sale.Customer?.FullName ?? (string.IsNullOrWhiteSpace(sale.Notes) ? "Counter Client" : sale.Notes);
            foreach (var item in sale.Items)
            {
                combinedJournal.Add(new DailySalesLineItemDto
                {
                    No = 0, // reindexed below
                    AppointmentId = 0,
                    ReferenceCode = $"SALE-#{sale.Id:D4}",
                    Time = saleTime,
                    Customer = customerName,
                    Barber = "Shop Counter",
                    Service = item.ProductName + (item.Quantity > 1 ? $" (x{item.Quantity})" : ""),
                    Amount = item.LineTotal,
                    FormattedAmount = FormattingHelpers.FormatPeso(item.LineTotal),
                    ItemType = "Retail Product"
                });
            }
        }

        // Re-index line item numbering
        for (int i = 0; i < combinedJournal.Count; i++)
        {
            combinedJournal[i].No = i + 1;
        }

        return new DailySalesReportDto
        {
            Date = date,
            DateFormatted = date.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture),
            BranchId = branchId,
            BranchName = branchName,
            TotalSales = totalSales,
            FormattedTotalSales = FormattingHelpers.FormatPeso(totalSales),
            CompletedCount = items.Count,
            ByService = byService,
            ByBarber = byBarber,
            Items = items,
            CombinedJournal = combinedJournal,
            ProductSales = new ProductSalesSummaryDto
            {
                Total = productSalesTotal,
                FormattedTotal = FormattingHelpers.FormatPeso(productSalesTotal),
                Count = daySales.Count,
                PerProduct = productSalesPerProduct
            },
            GrandTotal = grandTotal,
            FormattedGrandTotal = FormattingHelpers.FormatPeso(grandTotal)
        };
    }

    /// <inheritdoc />
    public async Task<MonthlySalesReportDto> GetMonthlySalesAsync(int year, int month, int? branchId = null, CancellationToken ct = default)
    {
        if (month < 1 || month > 12)
        {
            month = 1;
        }

        var monthStart = new LocalDate(year, month, 1);
        var nextMonthStart = monthStart.PlusMonths(1);
        var monthStartUtc = monthStart.AtStartOfDayInZone(_zone).ToInstant();
        var nextMonthStartUtc = nextMonthStart.AtStartOfDayInZone(_zone).ToInstant();
        var branchName = branchId.HasValue ? await ResolveBranchNameAsync(branchId, ct) : null;

        // Query all completed appointments in the month in Asia/Manila (BR-07, BR-11)
        var appointments = await _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Completed &&
                        a.StartsAt >= monthStartUtc &&
                        a.StartsAt < nextMonthStartUtc)
            .ToListAsync(ct);
        await _dbContext.HydrateAppointmentsAsync(appointments, includeCustomer: false, includeBarber: true, includeService: false, ct: ct);

        if (branchId.HasValue)
        {
            appointments = appointments
                .Where(a => a.BranchId == branchId.Value || a.Barber?.BranchId == branchId.Value)
                .ToList();
        }

        // Group appointments by their local calendar date in Asia/Manila
        var appointmentsByDate = appointments
            .GroupBy(a => a.StartsAt.InZone(_zone).Date)
            .ToDictionary(g => g.Key, g => g.ToList());

        // HW-2, INV-06: Query non-voided product sales in month
        var monthSalesQuery = _dbContext.ProductSales
            .AsNoTracking()
            .Where(s => !s.IsVoided && s.SoldAt >= monthStartUtc && s.SoldAt < nextMonthStartUtc);

        if (branchId.HasValue)
        {
            monthSalesQuery = monthSalesQuery.Where(s => s.BranchId == branchId.Value);
        }

        var monthProductSales = await monthSalesQuery.ToListAsync(ct);
        await _dbContext.HydrateProductSalesAsync(monthProductSales, ct);

        var productSalesByDate = monthProductSales
            .GroupBy(s => s.SoldAt.InZone(_zone).Date)
            .ToDictionary(g => g.Key, g => g.ToList());

        // Day-by-day totals for EVERY day of the month (zero days included)
        var daysInMonth = monthStart.Calendar.GetDaysInMonth(year, month);
        var dailyTotals = new List<MonthlyDaySalesDto>(daysInMonth);

        for (int d = 1; d <= daysInMonth; d++)
        {
            var dayDate = new LocalDate(year, month, d);
            decimal dayServiceSales = 0m;
            int dayApptsCount = 0;

            if (appointmentsByDate.TryGetValue(dayDate, out var dayAppts) && dayAppts.Count > 0)
            {
                dayServiceSales = dayAppts.Sum(a => a.Price);
                dayApptsCount = dayAppts.Count;
            }

            decimal dayProductSales = 0m;
            if (productSalesByDate.TryGetValue(dayDate, out var daySalesList) && daySalesList.Count > 0)
            {
                dayProductSales = daySalesList.Sum(s => s.TotalAmount);
            }

            var dayGrandTotal = dayServiceSales + dayProductSales;

            dailyTotals.Add(new MonthlyDaySalesDto
            {
                Day = d,
                Date = dayDate,
                DateFormatted = dayDate.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                DayOfWeek = dayDate.ToString("ddd", CultureInfo.InvariantCulture),
                CompletedCount = dayApptsCount,
                TotalSales = dayServiceSales,
                FormattedTotalSales = FormattingHelpers.FormatPeso(dayServiceSales),
                ProductSales = dayProductSales,
                FormattedProductSales = FormattingHelpers.FormatPeso(dayProductSales),
                GrandTotal = dayGrandTotal,
                FormattedGrandTotal = FormattingHelpers.FormatPeso(dayGrandTotal)
            });
        }

        // The month total must equal the sum of the daily totals (BR-11)
        var totalSales = dailyTotals.Sum(d => d.TotalSales);
        var totalCompleted = dailyTotals.Sum(d => d.CompletedCount);

        var byService = appointments
            .GroupBy(a => a.ServiceName)
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Count(),
                TotalSales = g.Sum(a => a.Price),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        var byBarber = appointments
            .GroupBy(a => a.Barber?.DisplayName ?? "Staff")
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Count(),
                TotalSales = g.Sum(a => a.Price),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        // Product sales breakdowns
        var allMonthPItems = monthProductSales.SelectMany(s => s.Items).ToList();
        var monthProductSalesTotal = monthProductSales.Sum(s => s.TotalAmount);
        var monthGrandTotal = totalSales + monthProductSalesTotal;

        var productSalesPerProduct = allMonthPItems
            .GroupBy(i => i.ProductName)
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Sum(x => x.Quantity),
                TotalSales = g.Sum(x => x.LineTotal),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(x => x.LineTotal))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        return new MonthlySalesReportDto
        {
            Year = year,
            Month = month,
            MonthName = monthStart.ToString("MMMM", CultureInfo.InvariantCulture),
            BranchId = branchId,
            BranchName = branchName,
            TotalSales = totalSales,
            FormattedTotalSales = FormattingHelpers.FormatPeso(totalSales),
            CompletedCount = totalCompleted,
            DailyTotals = dailyTotals,
            ByService = byService,
            ByBarber = byBarber,
            ProductSales = monthProductSalesTotal,
            FormattedProductSales = FormattingHelpers.FormatPeso(monthProductSalesTotal),
            ProductSalesCount = monthProductSales.Count,
            ProductSalesPerProduct = productSalesPerProduct,
            GrandTotal = monthGrandTotal,
            FormattedGrandTotal = FormattingHelpers.FormatPeso(monthGrandTotal)
        };
    }

    /// <inheritdoc />
    public async Task<WeeklySalesReportDto> GetWeeklySalesAsync(LocalDate weekDate, CancellationToken ct = default)
    {
        // Calculate Monday as the start of the week and Sunday as the end of the week in Asia/Manila (BR-11)
        int daysFromMonday = (int)weekDate.DayOfWeek - (int)IsoDayOfWeek.Monday;
        var monday = weekDate.PlusDays(-daysFromMonday);
        var sunday = monday.PlusDays(6);

        var weekStartUtc = monday.AtStartOfDayInZone(_zone).ToInstant();
        var nextWeekStartUtc = sunday.PlusDays(1).AtStartOfDayInZone(_zone).ToInstant();

        // Query all completed appointments in the week in Asia/Manila (BR-07, BR-11)
        var appointments = await _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Completed &&
                        a.StartsAt >= weekStartUtc &&
                        a.StartsAt < nextWeekStartUtc)
            .ToListAsync(ct);
        await _dbContext.HydrateAppointmentsAsync(appointments, includeCustomer: false, includeBarber: true, includeService: false, ct: ct);

        // Group appointments by their local calendar date in Asia/Manila
        var appointmentsByDate = appointments
            .GroupBy(a => a.StartsAt.InZone(_zone).Date)
            .ToDictionary(g => g.Key, g => g.ToList());

        // HW-2, INV-06: Query product sales in the week
        var weekProductSales = await _dbContext.ProductSales
            .AsNoTracking()
            .Where(s => s.SoldAt >= weekStartUtc && s.SoldAt < nextWeekStartUtc)
            .ToListAsync(ct);
        await _dbContext.HydrateProductSalesAsync(weekProductSales, ct);

        var productSalesByDate = weekProductSales
            .GroupBy(s => s.SoldAt.InZone(_zone).Date)
            .ToDictionary(g => g.Key, g => g.SelectMany(s => s.Items).ToList());

        // 7 day totals (Monday through Sunday)
        var dailyTotals = new List<WeeklyDaySalesDto>(7);
        for (int i = 0; i < 7; i++)
        {
            var dayDate = monday.PlusDays(i);
            decimal dayServiceSales = 0m;
            int dayApptsCount = 0;

            if (appointmentsByDate.TryGetValue(dayDate, out var dayAppts) && dayAppts.Count > 0)
            {
                dayServiceSales = dayAppts.Sum(a => a.Price);
                dayApptsCount = dayAppts.Count;
            }

            decimal dayProductSales = 0m;
            if (productSalesByDate.TryGetValue(dayDate, out var dayPItems) && dayPItems.Count > 0)
            {
                dayProductSales = dayPItems.Sum(x => x.LineTotal);
            }

            var dayGrandTotal = dayServiceSales + dayProductSales;

            dailyTotals.Add(new WeeklyDaySalesDto
            {
                DayIndex = i + 1,
                Date = dayDate,
                DateFormatted = dayDate.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                DayOfWeek = dayDate.ToString("ddd", CultureInfo.InvariantCulture),
                CompletedCount = dayApptsCount,
                TotalSales = dayServiceSales,
                FormattedTotalSales = FormattingHelpers.FormatPeso(dayServiceSales),
                ProductSales = dayProductSales,
                FormattedProductSales = FormattingHelpers.FormatPeso(dayProductSales),
                GrandTotal = dayGrandTotal,
                FormattedGrandTotal = FormattingHelpers.FormatPeso(dayGrandTotal)
            });
        }

        var totalSales = dailyTotals.Sum(d => d.TotalSales);
        var totalCompleted = dailyTotals.Sum(d => d.CompletedCount);

        var byService = appointments
            .GroupBy(a => a.ServiceName)
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Count(),
                TotalSales = g.Sum(a => a.Price),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        var byBarber = appointments
            .GroupBy(a => a.Barber?.DisplayName ?? "Staff")
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Count(),
                TotalSales = g.Sum(a => a.Price),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        var allWeekPItems = weekProductSales.SelectMany(s => s.Items).ToList();
        var weekProductSalesTotal = allWeekPItems.Sum(i => i.LineTotal);
        var weekGrandTotal = totalSales + weekProductSalesTotal;

        var productSalesPerProduct = allWeekPItems
            .GroupBy(i => i.ProductName)
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Sum(x => x.Quantity),
                TotalSales = g.Sum(x => x.LineTotal),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(x => x.LineTotal))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        return new WeeklySalesReportDto
        {
            WeekStartDate = monday,
            WeekEndDate = sunday,
            WeekRangeFormatted = $"{monday.ToString("MMM d", CultureInfo.InvariantCulture)} – {sunday.ToString("MMM d, yyyy", CultureInfo.InvariantCulture)}",
            TotalSales = totalSales,
            FormattedTotalSales = FormattingHelpers.FormatPeso(totalSales),
            CompletedCount = totalCompleted,
            DailyTotals = dailyTotals,
            ByService = byService,
            ByBarber = byBarber,
            ProductSales = weekProductSalesTotal,
            FormattedProductSales = FormattingHelpers.FormatPeso(weekProductSalesTotal),
            ProductSalesCount = weekProductSales.Count,
            ProductSalesPerProduct = productSalesPerProduct,
            GrandTotal = weekGrandTotal,
            FormattedGrandTotal = FormattingHelpers.FormatPeso(weekGrandTotal)
        };
    }

    /// <inheritdoc />
    public async Task<YearlySalesReportDto> GetYearlySalesAsync(int year, CancellationToken ct = default)
    {
        var yearStart = new LocalDate(year, 1, 1);
        var nextYearStart = new LocalDate(year + 1, 1, 1);
        var yearStartUtc = yearStart.AtStartOfDayInZone(_zone).ToInstant();
        var nextYearStartUtc = nextYearStart.AtStartOfDayInZone(_zone).ToInstant();

        // Query all completed appointments in the year in Asia/Manila (BR-07, BR-11)
        var appointments = await _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Completed &&
                        a.StartsAt >= yearStartUtc &&
                        a.StartsAt < nextYearStartUtc)
            .ToListAsync(ct);
        await _dbContext.HydrateAppointmentsAsync(appointments, includeCustomer: false, includeBarber: true, includeService: false, ct: ct);

        // Group appointments by their local calendar month in Asia/Manila
        var appointmentsByMonth = appointments
            .GroupBy(a => a.StartsAt.InZone(_zone).Month)
            .ToDictionary(g => g.Key, g => g.ToList());

        // HW-2, INV-06: Query product sales in the year
        var yearProductSales = await _dbContext.ProductSales
            .AsNoTracking()
            .Where(s => s.SoldAt >= yearStartUtc && s.SoldAt < nextYearStartUtc)
            .ToListAsync(ct);
        await _dbContext.HydrateProductSalesAsync(yearProductSales, ct);

        var productSalesByMonth = yearProductSales
            .GroupBy(s => s.SoldAt.InZone(_zone).Month)
            .ToDictionary(g => g.Key, g => g.SelectMany(s => s.Items).ToList());

        // 12 month totals (January through December)
        var monthlyTotals = new List<YearlyMonthSalesDto>(12);
        string[] monthNames = new[] { "", "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };
        string[] monthShorts = new[] { "", "Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec" };

        for (int m = 1; m <= 12; m++)
        {
            decimal monthServiceSales = 0m;
            int monthApptsCount = 0;

            if (appointmentsByMonth.TryGetValue(m, out var mAppts) && mAppts.Count > 0)
            {
                monthServiceSales = mAppts.Sum(a => a.Price);
                monthApptsCount = mAppts.Count;
            }

            decimal monthProductSales = 0m;
            if (productSalesByMonth.TryGetValue(m, out var mPItems) && mPItems.Count > 0)
            {
                monthProductSales = mPItems.Sum(x => x.LineTotal);
            }

            var monthGrandTotal = monthServiceSales + monthProductSales;

            monthlyTotals.Add(new YearlyMonthSalesDto
            {
                Month = m,
                MonthName = monthNames[m],
                MonthShort = monthShorts[m],
                CompletedCount = monthApptsCount,
                TotalSales = monthServiceSales,
                FormattedTotalSales = FormattingHelpers.FormatPeso(monthServiceSales),
                ProductSales = monthProductSales,
                FormattedProductSales = FormattingHelpers.FormatPeso(monthProductSales),
                GrandTotal = monthGrandTotal,
                FormattedGrandTotal = FormattingHelpers.FormatPeso(monthGrandTotal)
            });
        }

        var totalSales = monthlyTotals.Sum(d => d.TotalSales);
        var totalCompleted = monthlyTotals.Sum(d => d.CompletedCount);

        var byService = appointments
            .GroupBy(a => a.ServiceName)
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Count(),
                TotalSales = g.Sum(a => a.Price),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        var byBarber = appointments
            .GroupBy(a => a.Barber?.DisplayName ?? "Staff")
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Count(),
                TotalSales = g.Sum(a => a.Price),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        var allYearPItems = yearProductSales.SelectMany(s => s.Items).ToList();
        var yearProductSalesTotal = allYearPItems.Sum(i => i.LineTotal);
        var yearGrandTotal = totalSales + yearProductSalesTotal;

        var productSalesPerProduct = allYearPItems
            .GroupBy(i => i.ProductName)
            .Select(g => new GroupSalesBreakdownDto
            {
                Name = g.Key,
                Count = g.Sum(x => x.Quantity),
                TotalSales = g.Sum(x => x.LineTotal),
                FormattedTotalSales = FormattingHelpers.FormatPeso(g.Sum(x => x.LineTotal))
            })
            .OrderByDescending(g => g.TotalSales)
            .ThenBy(g => g.Name)
            .ToList();

        return new YearlySalesReportDto
        {
            Year = year,
            TotalSales = totalSales,
            FormattedTotalSales = FormattingHelpers.FormatPeso(totalSales),
            CompletedCount = totalCompleted,
            MonthlyTotals = monthlyTotals,
            ByService = byService,
            ByBarber = byBarber,
            ProductSales = yearProductSalesTotal,
            FormattedProductSales = FormattingHelpers.FormatPeso(yearProductSalesTotal),
            ProductSalesCount = yearProductSales.Count,
            ProductSalesPerProduct = productSalesPerProduct,
            GrandTotal = yearGrandTotal,
            FormattedGrandTotal = FormattingHelpers.FormatPeso(yearGrandTotal)
        };
    }

    /// <inheritdoc />
    public async Task<CustomerTransactionsReportDto> GetCustomerTransactionsAsync(
        int customerId,
        LocalDate? startDate = null,
        LocalDate? endDate = null,
        CancellationToken ct = default)
    {
        var customer = await _dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == customerId, ct);

        var query = _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.CustomerId == customerId && a.Status == AppointmentStatus.Completed);

        if (startDate.HasValue)
        {
            var startUtc = startDate.Value.AtStartOfDayInZone(_zone).ToInstant();
            query = query.Where(a => a.StartsAt >= startUtc);
        }

        if (endDate.HasValue)
        {
            var endUtc = endDate.Value.PlusDays(1).AtStartOfDayInZone(_zone).ToInstant();
            query = query.Where(a => a.StartsAt < endUtc);
        }

        // Newest first (RP-3, BR-12)
        var appointments = await query
            .OrderByDescending(a => a.StartsAt)
            .ToListAsync(ct);
        await _dbContext.HydrateAppointmentsAsync(appointments, includeCustomer: false, includeBarber: true, includeService: false, ct: ct);

        var items = appointments.Select(a =>
        {
            var zoned = a.StartsAt.InZone(_zone);
            return new CustomerTransactionItemDto
            {
                AppointmentId = a.Id,
                ReferenceCode = a.ReferenceCode,
                Date = zoned.Date,
                DateFormatted = zoned.Date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                TimeFormatted = zoned.ToString("h:mm tt", CultureInfo.InvariantCulture),
                Service = a.ServiceName,
                Barber = a.Barber?.DisplayName ?? "Staff",
                Status = "Completed",
                Amount = a.Price,
                FormattedAmount = FormattingHelpers.FormatPeso(a.Price)
            };
        }).ToList();

        var totalSpent = items.Sum(i => i.Amount);

        return new CustomerTransactionsReportDto
        {
            CustomerId = customerId,
            CustomerName = customer?.FullName ?? "Unknown Customer",
            CustomerEmail = customer?.Email,
            TotalSpent = totalSpent,
            FormattedTotalSpent = FormattingHelpers.FormatPeso(totalSpent),
            CompletedCount = items.Count,
            Transactions = items
        };
    }

    /// <inheritdoc />
    public async Task<BarberTransactionsReportDto> GetBarberTransactionsAsync(
        int barberId,
        LocalDate? startDate = null,
        LocalDate? endDate = null,
        CancellationToken ct = default)
    {
        var barber = await _dbContext.Barbers
            .AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == barberId, ct);

        var query = _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.BarberId == barberId && a.Status == AppointmentStatus.Completed);

        if (startDate.HasValue)
        {
            var startUtc = startDate.Value.AtStartOfDayInZone(_zone).ToInstant();
            query = query.Where(a => a.StartsAt >= startUtc);
        }

        if (endDate.HasValue)
        {
            var endUtc = endDate.Value.PlusDays(1).AtStartOfDayInZone(_zone).ToInstant();
            query = query.Where(a => a.StartsAt < endUtc);
        }

        // Newest first (RP-4, BR-12)
        var appointments = await query
            .OrderByDescending(a => a.StartsAt)
            .ToListAsync(ct);
        await _dbContext.HydrateAppointmentsAsync(appointments, includeCustomer: true, includeBarber: false, includeService: false, ct: ct);

        var effectiveRate = barber?.CommissionRate > 0 ? barber.CommissionRate : 0.50m;

        var items = appointments.Select(a =>
        {
            var zoned = a.StartsAt.InZone(_zone);
            var commission = a.Price * effectiveRate;
            var shopShare = a.Price - commission;
            return new BarberTransactionItemDto
            {
                AppointmentId = a.Id,
                ReferenceCode = a.ReferenceCode,
                Date = zoned.Date,
                DateFormatted = zoned.Date.ToString("MMM d, yyyy", CultureInfo.InvariantCulture),
                TimeFormatted = zoned.ToString("h:mm tt", CultureInfo.InvariantCulture),
                Customer = a.Customer?.FullName ?? "Walk-in Guest",
                Service = a.ServiceName,
                Amount = a.Price,
                FormattedAmount = FormattingHelpers.FormatPeso(a.Price),
                CommissionRate = effectiveRate,
                CommissionAmount = commission,
                FormattedCommissionAmount = FormattingHelpers.FormatPeso(commission),
                ShopShare = shopShare,
                FormattedShopShare = FormattingHelpers.FormatPeso(shopShare)
            };
        }).ToList();

        var totalSales = items.Sum(i => i.Amount);
        var totalCommission = items.Sum(i => i.CommissionAmount);
        var shopNetShare = totalSales - totalCommission;

        return new BarberTransactionsReportDto
        {
            BarberId = barberId,
            BarberName = barber?.DisplayName ?? "Unknown Barber",
            TotalSales = totalSales,
            FormattedTotalSales = FormattingHelpers.FormatPeso(totalSales),
            CommissionRate = effectiveRate,
            TotalCommission = totalCommission,
            FormattedTotalCommission = FormattingHelpers.FormatPeso(totalCommission),
            ShopNetShare = shopNetShare,
            FormattedShopNetShare = FormattingHelpers.FormatPeso(shopNetShare),
            CompletedCount = items.Count,
            Transactions = items
        };
    }

    /// <inheritdoc />
    public async Task<EndOfDayManifestDto> GetEndOfDayManifestAsync(LocalDate date, int? branchId = null, CancellationToken ct = default)
    {
        var dayStartUtc = date.AtStartOfDayInZone(_zone).ToInstant();
        var nextDayStartUtc = date.PlusDays(1).AtStartOfDayInZone(_zone).ToInstant();
        var branchName = await ResolveBranchNameAsync(branchId, ct);

        var completedAppts = await _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Completed &&
                        a.StartsAt >= dayStartUtc &&
                        a.StartsAt < nextDayStartUtc)
            .OrderBy(a => a.StartsAt)
            .ToListAsync(ct);
        await _dbContext.HydrateAppointmentsAsync(completedAppts, includeCustomer: true, includeBarber: true, includeService: false, includeBranch: true, ct: ct);

        if (branchId.HasValue)
        {
            completedAppts = completedAppts
                .Where(a => a.BranchId == branchId.Value || a.Barber?.BranchId == branchId.Value)
                .ToList();
        }

        var salesQuery = _dbContext.ProductSales
            .AsNoTracking()
            .Where(s => s.SoldAt >= dayStartUtc && s.SoldAt < nextDayStartUtc);

        if (branchId.HasValue)
        {
            salesQuery = salesQuery.Where(s => s.BranchId == branchId.Value);
        }

        var allSales = await salesQuery.OrderBy(s => s.SoldAt).ToListAsync(ct);
        await _dbContext.HydrateProductSalesAsync(allSales, ct);
        var settledSales = allSales.Where(s => !s.IsVoided).ToList();
        var voidedSales = allSales.Where(s => s.IsVoided).ToList();

        var serviceRevenue = completedAppts.Sum(a => a.Price);
        var productRevenue = settledSales.Sum(s => s.TotalAmount);
        var totalDiscounts = completedAppts.Sum(a => a.DiscountAmount) + settledSales.Sum(s => s.DiscountAmount);
        var grandTotal = serviceRevenue + productRevenue;

        // Payment breakdown across both services and settled product sales
        var methodTotals = new Dictionary<string, (int Count, decimal Service, decimal Product)>(StringComparer.OrdinalIgnoreCase);

        foreach (var a in completedAppts)
        {
            var method = string.IsNullOrWhiteSpace(a.PaymentMethod) ? "Cash" : a.PaymentMethod.Trim();
            methodTotals.TryGetValue(method, out var cur);
            methodTotals[method] = (cur.Count + 1, cur.Service + a.Price, cur.Product);
        }

        foreach (var s in settledSales)
        {
            var method = string.IsNullOrWhiteSpace(s.PaymentMethod) ? "Cash" : s.PaymentMethod.Trim();
            methodTotals.TryGetValue(method, out var cur);
            methodTotals[method] = (cur.Count + 1, cur.Service, cur.Product + s.TotalAmount);
        }

        var paymentBreakdown = methodTotals
            .Select(kvp => new PaymentMethodBreakdownDto
            {
                Method = kvp.Key,
                TransactionCount = kvp.Value.Count,
                ServiceAmount = kvp.Value.Service,
                ProductAmount = kvp.Value.Product,
                TotalAmount = kvp.Value.Service + kvp.Value.Product,
                FormattedTotalAmount = FormattingHelpers.FormatPeso(kvp.Value.Service + kvp.Value.Product)
            })
            .OrderByDescending(p => p.TotalAmount)
            .ToList();

        var staffTotals = new List<StaffManifestTotalDto>();
        staffTotals.AddRange(completedAppts
            .GroupBy(a => a.Barber?.DisplayName ?? "Staff")
            .Select(g => new StaffManifestTotalDto
            {
                StaffName = g.Key,
                RoleLabel = "Barber (Services)",
                TransactionCount = g.Count(),
                TotalAmount = g.Sum(a => a.Price),
                FormattedTotalAmount = FormattingHelpers.FormatPeso(g.Sum(a => a.Price))
            }));

        staffTotals.AddRange(settledSales
            .GroupBy(s => s.RecordedBy?.FullName ?? "Shop Counter")
            .Select(g => new StaffManifestTotalDto
            {
                StaffName = g.Key,
                RoleLabel = "Counter (Products)",
                TransactionCount = g.Count(),
                TotalAmount = g.Sum(s => s.TotalAmount),
                FormattedTotalAmount = FormattingHelpers.FormatPeso(g.Sum(s => s.TotalAmount))
            }));

        staffTotals = staffTotals
            .OrderByDescending(s => s.TotalAmount)
            .ThenBy(s => s.StaffName)
            .ToList();

        var entries = new List<DailySalesLineItemDto>();
        int idx = 1;
        foreach (var a in completedAppts)
        {
            entries.Add(new DailySalesLineItemDto
            {
                No = idx++,
                AppointmentId = a.Id,
                ReferenceCode = a.ReferenceCode,
                Time = a.StartsAt.InZone(_zone).ToString("h:mm tt", CultureInfo.InvariantCulture),
                Customer = a.Customer?.FullName ?? "Walk-in Guest",
                Barber = a.Barber?.DisplayName ?? "Staff",
                Service = $"{a.ServiceName} ({(string.IsNullOrWhiteSpace(a.PaymentMethod) ? "Cash" : a.PaymentMethod)})",
                Amount = a.Price,
                FormattedAmount = FormattingHelpers.FormatPeso(a.Price),
                ItemType = "Service"
            });
        }
        foreach (var s in settledSales)
        {
            var summaryNames = string.Join(", ", s.Items.Select(i => $"{i.ProductName} x{i.Quantity}"));
            entries.Add(new DailySalesLineItemDto
            {
                No = idx++,
                AppointmentId = 0,
                ReferenceCode = $"PS-{s.Id:D5}",
                Time = s.SoldAt.InZone(_zone).ToString("h:mm tt", CultureInfo.InvariantCulture),
                Customer = s.Customer?.FullName ?? "Walk-in Customer",
                Barber = s.RecordedBy?.FullName ?? "Shop Counter",
                Service = $"{summaryNames} ({(string.IsNullOrWhiteSpace(s.PaymentMethod) ? "Cash" : s.PaymentMethod)})",
                Amount = s.TotalAmount,
                FormattedAmount = FormattingHelpers.FormatPeso(s.TotalAmount),
                ItemType = "Retail Product"
            });
        }

        var voidedDtos = voidedSales.Select(v => new VoidedSaleItemDto
        {
            SaleId = v.Id,
            ReferenceCode = $"PS-{v.Id:D5}",
            Time = v.SoldAt.InZone(_zone).ToString("h:mm tt", CultureInfo.InvariantCulture),
            BranchName = v.Branch?.Name ?? "Shared",
            Amount = v.TotalAmount,
            FormattedAmount = FormattingHelpers.FormatPeso(v.TotalAmount),
            VoidReason = v.VoidReason
        }).ToList();

        var expectedCash = methodTotals.TryGetValue("Cash", out var cashTuple)
            ? cashTuple.Service + cashTuple.Product
            : 0m;

        var cashRecord = await _dbContext.DailyCashCounts
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Date == date && c.BranchId == branchId, ct);

        if (cashRecord?.RecordedById.HasValue == true)
        {
            cashRecord.RecordedBy = await _dbContext.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == cashRecord.RecordedById.Value, ct);
        }

        var cashDto = new DailyCashCountDto
        {
            IsRecorded = cashRecord != null,
            ExpectedCash = expectedCash,
            FormattedExpectedCash = FormattingHelpers.FormatPeso(expectedCash),
            ActualCashCounted = cashRecord?.ActualCashCounted ?? 0m,
            FormattedActualCashCounted = FormattingHelpers.FormatPeso(cashRecord?.ActualCashCounted ?? 0m),
            Variance = cashRecord != null ? cashRecord.ActualCashCounted - expectedCash : 0m,
            FormattedVariance = FormattingHelpers.FormatPeso(cashRecord != null ? cashRecord.ActualCashCounted - expectedCash : 0m),
            Notes = cashRecord?.Notes,
            RecordedByName = cashRecord?.RecordedBy?.FullName,
            RecordedAtFormatted = cashRecord?.RecordedAt.InZone(_zone).ToString("MMM d, yyyy · h:mm tt", CultureInfo.InvariantCulture)
        };

        return new EndOfDayManifestDto
        {
            Date = date,
            DateFormatted = date.ToString("MMMM d, yyyy", CultureInfo.InvariantCulture),
            BranchId = branchId,
            BranchName = branchName,
            CompletedServicesCount = completedAppts.Count,
            ServiceRevenue = serviceRevenue,
            FormattedServiceRevenue = FormattingHelpers.FormatPeso(serviceRevenue),
            ProductSalesCount = settledSales.Count,
            ProductRevenue = productRevenue,
            FormattedProductRevenue = FormattingHelpers.FormatPeso(productRevenue),
            TotalDiscounts = totalDiscounts,
            FormattedTotalDiscounts = FormattingHelpers.FormatPeso(totalDiscounts),
            GrandTotal = grandTotal,
            FormattedGrandTotal = FormattingHelpers.FormatPeso(grandTotal),
            VoidedSalesCount = voidedDtos.Count,
            VoidedSalesAmount = voidedDtos.Sum(v => v.Amount),
            FormattedVoidedSalesAmount = FormattingHelpers.FormatPeso(voidedDtos.Sum(v => v.Amount)),
            PaymentBreakdown = paymentBreakdown,
            StaffTotals = staffTotals,
            VoidedSales = voidedDtos,
            Entries = entries,
            CashReconciliation = cashDto
        };
    }

    /// <inheritdoc />
    public async Task<DailyCashCountDto> SaveDailyCashCountAsync(SaveDailyCashCountRequest request, int? userId, CancellationToken ct = default)
    {
        var date = LocalDatePattern.Iso.Parse(request.Date?.Trim() ?? string.Empty).TryGetValue(_clock.GetCurrentInstant().InZone(_zone).Date, out var parsed)
            ? parsed
            : _clock.GetCurrentInstant().InZone(_zone).Date;

        var manifest = await GetEndOfDayManifestAsync(date, request.BranchId, ct);
        var expectedCash = manifest.CashReconciliation.ExpectedCash;
        var variance = request.ActualCashCounted - expectedCash;
        var now = _clock.GetCurrentInstant();

        // Explicit upsert in code because PostgreSQL treats NULL BranchIds as distinct in unique indexes
        var existing = await _dbContext.DailyCashCounts
            .FirstOrDefaultAsync(c => c.Date == date && c.BranchId == request.BranchId, ct);

        if (existing == null)
        {
            existing = new DailyCashCount
            {
                Date = date,
                BranchId = request.BranchId,
                ExpectedCash = expectedCash,
                ActualCashCounted = request.ActualCashCounted,
                Variance = variance,
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                RecordedById = userId,
                RecordedAt = now
            };
            _dbContext.DailyCashCounts.Add(existing);
        }
        else
        {
            existing.ExpectedCash = expectedCash;
            existing.ActualCashCounted = request.ActualCashCounted;
            existing.Variance = variance;
            existing.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();
            existing.RecordedById = userId;
            existing.RecordedAt = now;
        }

        await _dbContext.SaveChangesAsync(ct);

        var recorderName = userId.HasValue
            ? await _dbContext.Users.Where(u => u.Id == userId.Value).Select(u => u.FullName).FirstOrDefaultAsync(ct)
            : null;

        return new DailyCashCountDto
        {
            IsRecorded = true,
            ExpectedCash = expectedCash,
            FormattedExpectedCash = FormattingHelpers.FormatPeso(expectedCash),
            ActualCashCounted = existing.ActualCashCounted,
            FormattedActualCashCounted = FormattingHelpers.FormatPeso(existing.ActualCashCounted),
            Variance = existing.Variance,
            FormattedVariance = FormattingHelpers.FormatPeso(existing.Variance),
            Notes = existing.Notes,
            RecordedByName = recorderName,
            RecordedAtFormatted = existing.RecordedAt.InZone(_zone).ToString("MMM d, yyyy · h:mm tt", CultureInfo.InvariantCulture)
        };
    }

    /// <inheritdoc />
    public async Task<InventoryReportDto> GetInventoryReportAsync(
        int? branchId = null,
        LocalDate? startDate = null,
        LocalDate? endDate = null,
        string? movementType = null,
        CancellationToken ct = default)
    {
        var branchName = await ResolveBranchNameAsync(branchId, ct);

        var products = await _dbContext.Products
            .AsNoTracking()
            .Where(p => p.IsActive)
            .OrderBy(p => p.Name)
            .ToListAsync(ct);

        var stockQuery = _dbContext.StockMovements.AsNoTracking();
        if (branchId.HasValue)
        {
            stockQuery = stockQuery.Where(m => m.BranchId == branchId.Value);
        }

        var stockMap = (await stockQuery.ToListAsync(ct))
            .GroupBy(m => m.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

        var stockSummary = products.Select(p =>
        {
            var stock = stockMap.GetValueOrDefault(p.Id, 0);
            var costValue = stock * p.CostPrice;
            var retailValue = stock * p.SellPrice;
            return new InventoryBranchStockRowDto
            {
                ProductId = p.Id,
                Sku = p.Sku,
                Name = p.Name,
                Category = p.Category,
                Unit = p.Unit,
                CurrentStock = stock,
                ReorderLevel = p.ReorderLevel,
                IsLowStock = stock <= p.ReorderLevel,
                CostValue = costValue,
                FormattedCostValue = FormattingHelpers.FormatPeso(costValue),
                RetailValue = retailValue,
                FormattedRetailValue = FormattingHelpers.FormatPeso(retailValue)
            };
        }).ToList();

        var movementsQuery = _dbContext.StockMovements
            .AsNoTracking()
            .AsQueryable();

        if (branchId.HasValue)
        {
            movementsQuery = movementsQuery.Where(m => m.BranchId == branchId.Value);
        }

        if (startDate.HasValue)
        {
            var startUtc = startDate.Value.AtStartOfDayInZone(_zone).ToInstant();
            movementsQuery = movementsQuery.Where(m => m.CreatedAt >= startUtc);
        }

        if (endDate.HasValue)
        {
            var endUtc = endDate.Value.PlusDays(1).AtStartOfDayInZone(_zone).ToInstant();
            movementsQuery = movementsQuery.Where(m => m.CreatedAt < endUtc);
        }

        if (!string.IsNullOrWhiteSpace(movementType) &&
            Enum.TryParse<StockMovementType>(movementType.Trim(), true, out var parsedType))
        {
            movementsQuery = movementsQuery.Where(m => m.Type == parsedType);
        }

        var movementsRaw = await movementsQuery
            .OrderByDescending(m => m.CreatedAt)
            .ThenByDescending(m => m.Id)
            .Take(100)
            .ToListAsync(ct);

        var moveProductIds = movementsRaw.Select(m => m.ProductId).Distinct().ToList();
        var moveProducts = moveProductIds.Count > 0
            ? await _dbContext.Products.AsNoTracking().Where(p => moveProductIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct)
            : new Dictionary<int, Product>();

        var moveBranchIds = movementsRaw.Where(m => m.BranchId.HasValue).Select(m => m.BranchId!.Value).Distinct().ToList();
        var moveBranches = moveBranchIds.Count > 0
            ? await _dbContext.Branches.AsNoTracking().Where(b => moveBranchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct)
            : new Dictionary<int, Branch>();

        var moveCreatorIds = movementsRaw.Where(m => m.CreatedById.HasValue).Select(m => m.CreatedById!.Value).Distinct().ToList();
        var moveCreators = moveCreatorIds.Count > 0
            ? await _dbContext.Users.AsNoTracking().Where(u => moveCreatorIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct)
            : new Dictionary<int, ApplicationUser>();

        var movements = movementsRaw.Select(m =>
        {
            moveProducts.TryGetValue(m.ProductId, out var prod);
            Branch? br = null;
            if (m.BranchId.HasValue) moveBranches.TryGetValue(m.BranchId.Value, out br);
            ApplicationUser? creator = null;
            if (m.CreatedById.HasValue) moveCreators.TryGetValue(m.CreatedById.Value, out creator);

            return new InventoryMovementReportRowDto
            {
                Id = m.Id,
                CreatedAtFormatted = m.CreatedAt.InZone(_zone).ToString("MMM d, yyyy · h:mm tt", CultureInfo.InvariantCulture),
                BranchName = br?.Name ?? "Shared",
                ProductName = prod?.Name ?? $"Product #{m.ProductId}",
                Sku = prod?.Sku ?? string.Empty,
                Type = m.Type.ToString(),
                Quantity = m.Quantity,
                Reason = m.Reason,
                ActorName = creator?.FullName
            };
        }).ToList();

        var totalCostVal = stockSummary.Sum(s => s.CostValue);
        var totalRetailVal = stockSummary.Sum(s => s.RetailValue);

        return new InventoryReportDto
        {
            BranchId = branchId,
            BranchName = branchName,
            TotalActiveProducts = stockSummary.Count,
            LowStockCount = stockSummary.Count(s => s.IsLowStock),
            OutOfStockCount = stockSummary.Count(s => s.CurrentStock <= 0),
            TotalCostValuation = totalCostVal,
            FormattedTotalCostValuation = FormattingHelpers.FormatPeso(totalCostVal),
            TotalRetailValuation = totalRetailVal,
            FormattedTotalRetailValuation = FormattingHelpers.FormatPeso(totalRetailVal),
            StockSummary = stockSummary,
            Movements = movements
        };
    }

    /// <inheritdoc />
    public async Task<EquipmentReportDto> GetEquipmentReportAsync(int? branchId = null, CancellationToken ct = default)
    {
        var today = _clock.GetCurrentInstant().InZone(_zone).Date;
        var branchName = await ResolveBranchNameAsync(branchId, ct);

        var eqQuery = _dbContext.Equipment
            .AsNoTracking()
            .AsQueryable();

        if (branchId.HasValue)
        {
            eqQuery = eqQuery.Where(e => e.BranchId == branchId.Value);
        }

        var equipment = await eqQuery.OrderBy(e => e.AssetTag).ToListAsync(ct);
        var eqBranchIds = equipment.Where(e => e.BranchId.HasValue).Select(e => e.BranchId!.Value).Distinct().ToList();
        var eqBranches = eqBranchIds.Count > 0
            ? await _dbContext.Branches.AsNoTracking().Where(b => eqBranchIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct)
            : new Dictionary<int, Branch>();
        foreach (var e in equipment)
        {
            if (e.BranchId.HasValue && eqBranches.TryGetValue(e.BranchId.Value, out var br)) e.Branch = br;
        }

        var eqDict = equipment.ToDictionary(e => e.Id);
        var eqIds = equipment.Select(e => e.Id).ToList();

        var activeAssignments = eqIds.Count > 0
            ? await _dbContext.EquipmentAssignments
                .AsNoTracking()
                .Where(a => eqIds.Contains(a.EquipmentId) && a.ReturnedAt == null)
                .ToListAsync(ct)
            : new List<EquipmentAssignment>();

        var assignBarberIds = activeAssignments.Select(a => a.BarberId).Distinct().ToList();
        var assignBarbers = assignBarberIds.Count > 0
            ? await _dbContext.Barbers.AsNoTracking().Where(b => assignBarberIds.Contains(b.Id)).ToDictionaryAsync(b => b.Id, ct)
            : new Dictionary<int, Barber>();

        var assignmentByEq = activeAssignments
            .GroupBy(a => a.EquipmentId)
            .ToDictionary(
                g => g.Key,
                g => assignBarbers.TryGetValue(g.First().BarberId, out var br) ? br.DisplayName : "Barber");

        var allChecks = eqIds.Count > 0
            ? await _dbContext.EquipmentChecks
                .AsNoTracking()
                .Where(c => eqIds.Contains(c.EquipmentId))
                .OrderByDescending(c => c.CheckedAt)
                .ThenByDescending(c => c.Id)
                .ToListAsync(ct)
            : new List<EquipmentCheck>();

        var checkerIds = allChecks.Where(c => c.CheckedById.HasValue).Select(c => c.CheckedById!.Value).Distinct().ToList();
        var checkers = checkerIds.Count > 0
            ? await _dbContext.Users.AsNoTracking().Where(u => checkerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, ct)
            : new Dictionary<int, ApplicationUser>();

        foreach (var c in allChecks)
        {
            if (eqDict.TryGetValue(c.EquipmentId, out var eq)) c.Equipment = eq;
            if (c.CheckedById.HasValue && checkers.TryGetValue(c.CheckedById.Value, out var u)) c.CheckedBy = u;
        }

        var latestCheckByEq = allChecks
            .GroupBy(c => c.EquipmentId)
            .ToDictionary(g => g.Key, g => g.First());

        int overdueCount = 0;
        var flaggedItems = new List<EquipmentReportItemRowDto>();

        foreach (var eq in equipment.Where(e => e.Status != EquipmentStatus.Retired))
        {
            latestCheckByEq.TryGetValue(eq.Id, out var latestCheck);
            var reasons = new List<string>();
            int daysOverdue = 0;

            if (eq.Condition == EquipmentCondition.Poor)
                reasons.Add("Poor Condition");
            if (eq.Status == EquipmentStatus.UnderMaintenance)
                reasons.Add("Under Maintenance");
            else if (eq.Status == EquipmentStatus.OutOfService)
                reasons.Add("Out of Service");

            if (latestCheck != null && today > latestCheck.NextCheckDue)
            {
                daysOverdue = Period.Between(latestCheck.NextCheckDue, today, PeriodUnits.Days).Days;
                overdueCount++;
                reasons.Add($"Overdue ({daysOverdue}d)");
            }

            if (reasons.Count > 0)
            {
                flaggedItems.Add(new EquipmentReportItemRowDto
                {
                    Id = eq.Id,
                    AssetTag = eq.AssetTag,
                    Name = eq.Name,
                    Category = eq.Category,
                    BranchName = eq.Branch?.Name ?? "Unassigned",
                    Condition = eq.Condition.ToString(),
                    Status = eq.Status.ToString(),
                    AssignedBarber = assignmentByEq.GetValueOrDefault(eq.Id),
                    NextCheckDue = latestCheck?.NextCheckDue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    DaysOverdue = daysOverdue,
                    FlagSummary = string.Join(" · ", reasons)
                });
            }
        }

        var recentInspections = allChecks.Take(40).Select(c => new EquipmentInspectionLogRowDto
        {
            Id = c.Id,
            CheckedAtFormatted = c.CheckedAt.InZone(_zone).ToString("MMM d, yyyy · h:mm tt", CultureInfo.InvariantCulture),
            AssetTag = c.Equipment?.AssetTag ?? string.Empty,
            EquipmentName = c.Equipment?.Name ?? "Equipment",
            BranchName = c.Equipment?.Branch?.Name ?? "Unassigned",
            Condition = c.Condition.ToString(),
            NextCheckDue = c.NextCheckDue.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            CheckedByName = c.CheckedBy?.FullName ?? "Admin",
            Notes = c.Notes
        }).ToList();

        return new EquipmentReportDto
        {
            BranchId = branchId,
            BranchName = branchName,
            TotalEquipment = equipment.Count,
            InServiceCount = equipment.Count(e => e.Status == EquipmentStatus.InService),
            UnderMaintenanceCount = equipment.Count(e => e.Status == EquipmentStatus.UnderMaintenance),
            OutOfServiceCount = equipment.Count(e => e.Status == EquipmentStatus.OutOfService),
            RetiredCount = equipment.Count(e => e.Status == EquipmentStatus.Retired),
            PoorConditionCount = equipment.Count(e => e.Status != EquipmentStatus.Retired && e.Condition == EquipmentCondition.Poor),
            OverdueCount = overdueCount,
            FlaggedItems = flaggedItems,
            RecentInspections = recentInspections
        };
    }

    /// <inheritdoc />
    public async Task<BranchComparisonReportDto> GetBranchComparisonAsync(
        LocalDate? startDate = null,
        LocalDate? endDate = null,
        CancellationToken ct = default)
    {
        var branches = await _dbContext.Branches
            .AsNoTracking()
            .Where(b => b.IsActive)
            .OrderBy(b => b.Name)
            .ToListAsync(ct);

        var startUtc = startDate?.AtStartOfDayInZone(_zone).ToInstant();
        var endUtc = endDate?.PlusDays(1).AtStartOfDayInZone(_zone).ToInstant();

        var apptsQuery = _dbContext.Appointments
            .AsNoTracking()
            .Where(a => a.Status == AppointmentStatus.Completed);

        var salesQuery = _dbContext.ProductSales
            .AsNoTracking()
            .Where(s => !s.IsVoided);

        if (startUtc.HasValue)
        {
            apptsQuery = apptsQuery.Where(a => a.StartsAt >= startUtc.Value);
            salesQuery = salesQuery.Where(s => s.SoldAt >= startUtc.Value);
        }

        if (endUtc.HasValue)
        {
            apptsQuery = apptsQuery.Where(a => a.StartsAt < endUtc.Value);
            salesQuery = salesQuery.Where(s => s.SoldAt < endUtc.Value);
        }

        var completedAppts = await apptsQuery.ToListAsync(ct);
        await _dbContext.HydrateAppointmentsAsync(completedAppts, includeCustomer: false, includeBarber: true, includeService: false, ct: ct);

        var settledSales = await salesQuery.ToListAsync(ct);

        var rawActiveBarbers = await _dbContext.Barbers
            .AsNoTracking()
            .Where(b => b.IsActive)
            .ToListAsync(ct);
        await _dbContext.HydrateBarbersAsync(rawActiveBarbers, includeUser: true, includeBranch: false, ct: ct);
        var activeBarbers = rawActiveBarbers
            .Where(b => b.User == null || b.User.IsActive)
            .Select(b => new { b.Id, b.BranchId })
            .ToList();

        var activeProducts = await _dbContext.Products
            .AsNoTracking()
            .Where(p => p.IsActive)
            .Select(p => new { p.Id, p.ReorderLevel })
            .ToListAsync(ct);

        var branchMovementsRaw = await _dbContext.StockMovements
            .AsNoTracking()
            .Where(m => m.BranchId != null)
            .ToListAsync(ct);
        var branchMovements = branchMovementsRaw
            .GroupBy(m => new { BranchId = m.BranchId!.Value, m.ProductId })
            .Select(g => new { g.Key.BranchId, g.Key.ProductId, Stock = g.Sum(x => x.Quantity) })
            .ToList();

        var activeEq = await _dbContext.Equipment
            .AsNoTracking()
            .Where(e => e.Status != EquipmentStatus.Retired && e.BranchId != null)
            .ToListAsync(ct);

        var rows = branches.Select(b =>
        {
            var bAppts = completedAppts.Where(a => (a.BranchId ?? a.Barber?.BranchId) == b.Id).ToList();
            var bSales = settledSales.Where(s => s.BranchId == b.Id).ToList();
            var serviceRev = bAppts.Sum(a => a.Price);
            var productRev = bSales.Sum(s => s.TotalAmount);
            var grandTotal = serviceRev + productRev;

            var stockByProd = branchMovements
                .Where(m => m.BranchId == b.Id)
                .ToDictionary(m => m.ProductId, m => m.Stock);

            var lowStockCount = activeProducts.Count(p => stockByProd.GetValueOrDefault(p.Id, 0) <= p.ReorderLevel);
            var flaggedEq = activeEq.Count(e => e.BranchId == b.Id &&
                (e.Condition == EquipmentCondition.Poor ||
                 e.Status == EquipmentStatus.UnderMaintenance ||
                 e.Status == EquipmentStatus.OutOfService));

            return new BranchComparisonRowDto
            {
                BranchId = b.Id,
                BranchName = b.Name,
                CompletedBookings = bAppts.Count,
                ServiceRevenue = serviceRev,
                FormattedServiceRevenue = FormattingHelpers.FormatPeso(serviceRev),
                ProductRevenue = productRev,
                FormattedProductRevenue = FormattingHelpers.FormatPeso(productRev),
                GrandTotal = grandTotal,
                FormattedGrandTotal = FormattingHelpers.FormatPeso(grandTotal),
                ActiveBarbersCount = activeBarbers.Count(br => br.BranchId == b.Id),
                LowStockCount = lowStockCount,
                FlaggedEquipmentCount = flaggedEq
            };
        }).OrderByDescending(r => r.GrandTotal).ToList();

        var totalService = rows.Sum(r => r.ServiceRevenue);
        var totalProduct = rows.Sum(r => r.ProductRevenue);
        var totalGrand = totalService + totalProduct;

        var periodLabel = (startDate.HasValue || endDate.HasValue)
            ? $"{startDate?.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) ?? "Beginning"} – {endDate?.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) ?? "Present"}"
            : "All Recorded Activity";

        return new BranchComparisonReportDto
        {
            PeriodLabel = periodLabel,
            TotalCompletedBookings = rows.Sum(r => r.CompletedBookings),
            ConsolidatedServiceRevenue = totalService,
            FormattedConsolidatedServiceRevenue = FormattingHelpers.FormatPeso(totalService),
            ConsolidatedProductRevenue = totalProduct,
            FormattedConsolidatedProductRevenue = FormattingHelpers.FormatPeso(totalProduct),
            ConsolidatedGrandTotal = totalGrand,
            FormattedConsolidatedGrandTotal = FormattingHelpers.FormatPeso(totalGrand),
            Branches = rows
        };
    }
}

