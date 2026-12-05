using BarberBook.Web.Models.Reports;
using NodaTime;

namespace BarberBook.Web.Services;

public interface IReportingService
{
    /// <summary>
    /// RP-1: Generates daily sales report including total sales, completed appointment count,
    /// breakdowns per service and per barber, and line-item rows matching the sample in §7.3.
    /// Only 'completed' appointments are counted (BR-07, BR-08, BR-11).
    /// </summary>
    Task<DailySalesReportDto> GetDailySalesAsync(LocalDate date, int? branchId = null, CancellationToken ct = default);

    /// <summary>
    /// RP-2: Generates monthly sales report including month total, day-by-day totals for all days
    /// of the month (zero days included), and breakdowns per service and per barber (BR-11).
    /// Month total equals the sum of the daily totals.
    /// </summary>
    Task<MonthlySalesReportDto> GetMonthlySalesAsync(int year, int month, int? branchId = null, CancellationToken ct = default);

    /// <summary>
    /// Generates weekly sales report covering 7 calendar days (Monday to Sunday) in Asia/Manila,
    /// including day-by-day totals for each day of the week, grand totals, and breakdowns per service and per barber.
    /// Only 'completed' appointments are counted (BR-07, BR-11).
    /// </summary>
    Task<WeeklySalesReportDto> GetWeeklySalesAsync(LocalDate weekDate, CancellationToken ct = default);

    /// <summary>
    /// Generates yearly sales report covering all 12 months (January to December) in Asia/Manila,
    /// including month-by-month totals for each month of the year, grand totals, and breakdowns per service and per barber.
    /// Only 'completed' appointments are counted (BR-07, BR-11).
    /// </summary>
    Task<YearlySalesReportDto> GetYearlySalesAsync(int year, CancellationToken ct = default);

    /// <summary>
    /// RP-3: Generates customer transaction ledger including date, service, barber, status,
    /// amount (newest first) and total spent. Supports optional date range filtering (BR-12).
    /// </summary>
    Task<CustomerTransactionsReportDto> GetCustomerTransactionsAsync(
        int customerId,
        LocalDate? startDate = null,
        LocalDate? endDate = null,
        CancellationToken ct = default);

    /// <summary>
    /// RP-4, BF-5: Generates barber transaction records including date, customer, service,
    /// amount and the barber's total sales. Supports optional date range filtering (BR-12).
    /// </summary>
    Task<BarberTransactionsReportDto> GetBarberTransactionsAsync(
        int barberId,
        LocalDate? startDate = null,
        LocalDate? endDate = null,
        CancellationToken ct = default);

    /// <summary>
    /// RP-5 (V1): End-of-day sales manifest with payment breakdown, discounts, voided sales,
    /// per-staff totals, and manual cash count reconciliation.
    /// </summary>
    Task<EndOfDayManifestDto> GetEndOfDayManifestAsync(LocalDate date, int? branchId = null, CancellationToken ct = default);

    /// <summary>
    /// RP-5 (V1): Records or updates manual cash drawer count for end-of-day reconciliation.
    /// </summary>
    Task<DailyCashCountDto> SaveDailyCashCountAsync(SaveDailyCashCountRequest request, int? userId, CancellationToken ct = default);

    /// <summary>
    /// RP-6 (V1): Generates inventory stock levels, low-stock items, and movement/transfer history.
    /// </summary>
    Task<InventoryReportDto> GetInventoryReportAsync(
        int? branchId = null,
        LocalDate? startDate = null,
        LocalDate? endDate = null,
        string? movementType = null,
        CancellationToken ct = default);

    /// <summary>
    /// RP-7 (V1): Generates equipment status/condition summary, flagged items, and inspection log.
    /// </summary>
    Task<EquipmentReportDto> GetEquipmentReportAsync(int? branchId = null, CancellationToken ct = default);

    /// <summary>
    /// RP-8 (V1): Generates consolidated cross-branch comparison for Brand Owner / Admin.
    /// </summary>
    Task<BranchComparisonReportDto> GetBranchComparisonAsync(
        LocalDate? startDate = null,
        LocalDate? endDate = null,
        CancellationToken ct = default);
}

