using NodaTime;

namespace BarberBook.Web.Models.Reports;

public class DailySalesReportDto
{
    public LocalDate Date { get; set; }
    public string DateFormatted { get; set; } = string.Empty;
    public int? BranchId { get; set; }
    public string? BranchName { get; set; }
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = "₱0.00";
    public decimal ServiceSales { get => TotalSales; set => TotalSales = value; }
    public string FormattedServiceSales => FormattedTotalSales;
    public int CompletedCount { get; set; }
    public List<GroupSalesBreakdownDto> ByService { get; set; } = new();
    public List<GroupSalesBreakdownDto> ByBarber { get; set; } = new();
    public List<DailySalesLineItemDto> Items { get; set; } = new();
    public List<DailySalesLineItemDto> CombinedJournal { get; set; } = new();

    // HW-2, INV-06: Product sales reported separately beside service sales; Grand total = both
    public ProductSalesSummaryDto ProductSales { get; set; } = new();
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
}

public class ProductSalesSummaryDto
{
    public decimal Total { get; set; }
    public string FormattedTotal { get; set; } = "₱0.00";
    public int Count { get; set; }
    public List<GroupSalesBreakdownDto> PerProduct { get; set; } = new();
}

public class DailySalesLineItemDto
{
    public int No { get; set; }
    public int AppointmentId { get; set; }
    public string ReferenceCode { get; set; } = string.Empty;
    public string Time { get; set; } = string.Empty;
    public string Customer { get; set; } = string.Empty;
    public string Barber { get; set; } = string.Empty;
    public string Service { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string FormattedAmount { get; set; } = string.Empty;
    public string ItemType { get; set; } = "Service";
}

public class GroupSalesBreakdownDto
{
    public string Name { get; set; } = string.Empty;
    public int Count { get; set; }
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = string.Empty;
}

public class MonthlySalesReportDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string MonthName { get; set; } = string.Empty;
    public int? BranchId { get; set; }
    public string? BranchName { get; set; }
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = "₱0.00";
    public decimal ServiceSales { get => TotalSales; set => TotalSales = value; }
    public string FormattedServiceSales => FormattedTotalSales;
    public int CompletedCount { get; set; }
    public List<MonthlyDaySalesDto> DailyTotals { get; set; } = new();
    public List<GroupSalesBreakdownDto> ByService { get; set; } = new();
    public List<GroupSalesBreakdownDto> ByBarber { get; set; } = new();

    // HW-2, INV-06: Product sales reported separately beside service sales; Grand total = both
    public decimal ProductSales { get; set; }
    public string FormattedProductSales { get; set; } = "₱0.00";
    public int ProductSalesCount { get; set; }
    public List<GroupSalesBreakdownDto> ProductSalesPerProduct { get; set; } = new();
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
}

public class MonthlyDaySalesDto
{
    public int Day { get; set; }
    public LocalDate Date { get; set; }
    public string DateFormatted { get; set; } = string.Empty;
    public string DayOfWeek { get; set; } = string.Empty;
    public int CompletedCount { get; set; }
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = "₱0.00";
    public decimal ServiceSales { get => TotalSales; set => TotalSales = value; }
    public string FormattedServiceSales => FormattedTotalSales;

    // HW-2, INV-06
    public decimal ProductSales { get; set; }
    public string FormattedProductSales { get; set; } = "₱0.00";
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
}

public class WeeklySalesReportDto
{
    public LocalDate WeekStartDate { get; set; }
    public LocalDate WeekEndDate { get; set; }
    public string WeekRangeFormatted { get; set; } = string.Empty;
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = "₱0.00";
    public decimal ServiceSales { get => TotalSales; set => TotalSales = value; }
    public string FormattedServiceSales => FormattedTotalSales;
    public int CompletedCount { get; set; }
    public List<WeeklyDaySalesDto> DailyTotals { get; set; } = new();
    public List<GroupSalesBreakdownDto> ByService { get; set; } = new();
    public List<GroupSalesBreakdownDto> ByBarber { get; set; } = new();
    public decimal ProductSales { get; set; }
    public string FormattedProductSales { get; set; } = "₱0.00";
    public int ProductSalesCount { get; set; }
    public List<GroupSalesBreakdownDto> ProductSalesPerProduct { get; set; } = new();
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
}

public class WeeklyDaySalesDto
{
    public int DayIndex { get; set; }
    public LocalDate Date { get; set; }
    public string DateFormatted { get; set; } = string.Empty;
    public string DayOfWeek { get; set; } = string.Empty;
    public int CompletedCount { get; set; }
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = "₱0.00";
    public decimal ServiceSales { get => TotalSales; set => TotalSales = value; }
    public string FormattedServiceSales => FormattedTotalSales;
    public decimal ProductSales { get; set; }
    public string FormattedProductSales { get; set; } = "₱0.00";
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
}

public class YearlySalesReportDto
{
    public int Year { get; set; }
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = "₱0.00";
    public decimal ServiceSales { get => TotalSales; set => TotalSales = value; }
    public string FormattedServiceSales => FormattedTotalSales;
    public int CompletedCount { get; set; }
    public List<YearlyMonthSalesDto> MonthlyTotals { get; set; } = new();
    public List<GroupSalesBreakdownDto> ByService { get; set; } = new();
    public List<GroupSalesBreakdownDto> ByBarber { get; set; } = new();
    public decimal ProductSales { get; set; }
    public string FormattedProductSales { get; set; } = "₱0.00";
    public int ProductSalesCount { get; set; }
    public List<GroupSalesBreakdownDto> ProductSalesPerProduct { get; set; } = new();
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
}

public class YearlyMonthSalesDto
{
    public int Month { get; set; }
    public string MonthName { get; set; } = string.Empty;
    public string MonthShort { get; set; } = string.Empty;
    public int CompletedCount { get; set; }
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = "₱0.00";
    public decimal ServiceSales { get => TotalSales; set => TotalSales = value; }
    public string FormattedServiceSales => FormattedTotalSales;
    public decimal ProductSales { get; set; }
    public string FormattedProductSales { get; set; } = "₱0.00";
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
}

public class CustomerTransactionsReportDto
{
    public int CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerEmail { get; set; }
    public decimal TotalSpent { get; set; }
    public string FormattedTotalSpent { get; set; } = "₱0.00";
    public int CompletedCount { get; set; }
    public List<CustomerTransactionItemDto> Transactions { get; set; } = new();
}

public class CustomerTransactionItemDto
{
    public int AppointmentId { get; set; }
    public string ReferenceCode { get; set; } = string.Empty;
    public LocalDate Date { get; set; }
    public string DateFormatted { get; set; } = string.Empty;
    public string TimeFormatted { get; set; } = string.Empty;
    public string Service { get; set; } = string.Empty;
    public string Barber { get; set; } = string.Empty;
    public string Status { get; set; } = "Completed";
    public decimal Amount { get; set; }
    public string FormattedAmount { get; set; } = string.Empty;
    public string ItemType { get; set; } = "Service";
}

public class BarberTransactionsReportDto
{
    public int BarberId { get; set; }
    public string BarberName { get; set; } = string.Empty;
    public decimal TotalSales { get; set; }
    public string FormattedTotalSales { get; set; } = "₱0.00";
    public int CompletedCount { get; set; }

    // Barber commission computation (standard 50% split)
    public decimal CommissionRate { get; set; } = 0.50m;
    public decimal TotalCommission { get; set; }
    public string FormattedTotalCommission { get; set; } = "₱0.00";
    public decimal ShopNetShare { get; set; }
    public string FormattedShopNetShare { get; set; } = "₱0.00";

    public List<BarberTransactionItemDto> Transactions { get; set; } = new();
}

public class BarberTransactionItemDto
{
    public int AppointmentId { get; set; }
    public string ReferenceCode { get; set; } = string.Empty;
    public LocalDate Date { get; set; }
    public string DateFormatted { get; set; } = string.Empty;
    public string TimeFormatted { get; set; } = string.Empty;
    public string Customer { get; set; } = string.Empty;
    public string Service { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string FormattedAmount { get; set; } = string.Empty;
    public string ItemType { get; set; } = "Service";

    // Commission per transaction
    public decimal CommissionRate { get; set; } = 0.50m;
    public decimal CommissionAmount { get; set; }
    public string FormattedCommissionAmount { get; set; } = "₱0.00";
    public decimal ShopShare { get; set; }
    public string FormattedShopShare { get; set; } = "₱0.00";
}

// ==========================================
// V1 Alignment Reports (RP-5 .. RP-8)
// ==========================================

public class EndOfDayManifestDto
{
    public LocalDate Date { get; set; }
    public string DateFormatted { get; set; } = string.Empty;
    public int? BranchId { get; set; }
    public string BranchName { get; set; } = "All Branches";
    public int CompletedServicesCount { get; set; }
    public decimal ServiceRevenue { get; set; }
    public string FormattedServiceRevenue { get; set; } = "₱0.00";
    public int ProductSalesCount { get; set; }
    public decimal ProductRevenue { get; set; }
    public string FormattedProductRevenue { get; set; } = "₱0.00";
    public decimal TotalDiscounts { get; set; }
    public string FormattedTotalDiscounts { get; set; } = "₱0.00";
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
    public int VoidedSalesCount { get; set; }
    public decimal VoidedSalesAmount { get; set; }
    public string FormattedVoidedSalesAmount { get; set; } = "₱0.00";
    public List<PaymentMethodBreakdownDto> PaymentBreakdown { get; set; } = new();
    public List<StaffManifestTotalDto> StaffTotals { get; set; } = new();
    public List<VoidedSaleItemDto> VoidedSales { get; set; } = new();
    public List<DailySalesLineItemDto> Entries { get; set; } = new();
    public DailyCashCountDto CashReconciliation { get; set; } = new();
}

public class PaymentMethodBreakdownDto
{
    public string Method { get; set; } = "Cash";
    public int TransactionCount { get; set; }
    public decimal ServiceAmount { get; set; }
    public decimal ProductAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string FormattedTotalAmount { get; set; } = "₱0.00";
}

public class StaffManifestTotalDto
{
    public string StaffName { get; set; } = string.Empty;
    public string RoleLabel { get; set; } = string.Empty;
    public int TransactionCount { get; set; }
    public decimal TotalAmount { get; set; }
    public string FormattedTotalAmount { get; set; } = "₱0.00";
}

public class VoidedSaleItemDto
{
    public int SaleId { get; set; }
    public string ReferenceCode { get; set; } = string.Empty;
    public string Time { get; set; } = string.Empty;
    public string BranchName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string FormattedAmount { get; set; } = "₱0.00";
    public string? VoidReason { get; set; }
}

public class DailyCashCountDto
{
    public bool IsRecorded { get; set; }
    public decimal ExpectedCash { get; set; }
    public string FormattedExpectedCash { get; set; } = "₱0.00";
    public decimal ActualCashCounted { get; set; }
    public string FormattedActualCashCounted { get; set; } = "₱0.00";
    public decimal Variance { get; set; }
    public string FormattedVariance { get; set; } = "₱0.00";
    public string? Notes { get; set; }
    public string? RecordedByName { get; set; }
    public string? RecordedAtFormatted { get; set; }
}

public class SaveDailyCashCountRequest
{
    public string Date { get; set; } = string.Empty;
    public int? BranchId { get; set; }
    public decimal ActualCashCounted { get; set; }
    public string? Notes { get; set; }
}

public class InventoryReportDto
{
    public int? BranchId { get; set; }
    public string BranchName { get; set; } = "All Branches";
    public int TotalActiveProducts { get; set; }
    public int LowStockCount { get; set; }
    public int OutOfStockCount { get; set; }
    public decimal TotalCostValuation { get; set; }
    public string FormattedTotalCostValuation { get; set; } = "₱0.00";
    public decimal TotalRetailValuation { get; set; }
    public string FormattedTotalRetailValuation { get; set; } = "₱0.00";
    public List<InventoryBranchStockRowDto> StockSummary { get; set; } = new();
    public List<InventoryMovementReportRowDto> Movements { get; set; } = new();
}

public class InventoryBranchStockRowDto
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public int CurrentStock { get; set; }
    public int ReorderLevel { get; set; }
    public bool IsLowStock { get; set; }
    public decimal CostValue { get; set; }
    public string FormattedCostValue { get; set; } = "₱0.00";
    public decimal RetailValue { get; set; }
    public string FormattedRetailValue { get; set; } = "₱0.00";
}

public class InventoryMovementReportRowDto
{
    public int Id { get; set; }
    public string CreatedAtFormatted { get; set; } = string.Empty;
    public string BranchName { get; set; } = "Shared";
    public string ProductName { get; set; } = string.Empty;
    public string Sku { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public string? Reason { get; set; }
    public string? ActorName { get; set; }
}

public class EquipmentReportDto
{
    public int? BranchId { get; set; }
    public string BranchName { get; set; } = "All Branches";
    public int TotalEquipment { get; set; }
    public int InServiceCount { get; set; }
    public int UnderMaintenanceCount { get; set; }
    public int OutOfServiceCount { get; set; }
    public int RetiredCount { get; set; }
    public int PoorConditionCount { get; set; }
    public int OverdueCount { get; set; }
    public List<EquipmentReportItemRowDto> FlaggedItems { get; set; } = new();
    public List<EquipmentInspectionLogRowDto> RecentInspections { get; set; } = new();
}

public class EquipmentReportItemRowDto
{
    public int Id { get; set; }
    public string AssetTag { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string BranchName { get; set; } = "Unassigned";
    public string Condition { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? AssignedBarber { get; set; }
    public string? NextCheckDue { get; set; }
    public int DaysOverdue { get; set; }
    public string FlagSummary { get; set; } = string.Empty;
}

public class EquipmentInspectionLogRowDto
{
    public int Id { get; set; }
    public string CheckedAtFormatted { get; set; } = string.Empty;
    public string AssetTag { get; set; } = string.Empty;
    public string EquipmentName { get; set; } = string.Empty;
    public string BranchName { get; set; } = "Unassigned";
    public string Condition { get; set; } = string.Empty;
    public string NextCheckDue { get; set; } = string.Empty;
    public string CheckedByName { get; set; } = string.Empty;
    public string? Notes { get; set; }
}

public class BranchComparisonReportDto
{
    public string PeriodLabel { get; set; } = string.Empty;
    public int TotalCompletedBookings { get; set; }
    public decimal ConsolidatedServiceRevenue { get; set; }
    public string FormattedConsolidatedServiceRevenue { get; set; } = "₱0.00";
    public decimal ConsolidatedProductRevenue { get; set; }
    public string FormattedConsolidatedProductRevenue { get; set; } = "₱0.00";
    public decimal ConsolidatedGrandTotal { get; set; }
    public string FormattedConsolidatedGrandTotal { get; set; } = "₱0.00";
    public List<BranchComparisonRowDto> Branches { get; set; } = new();
}

public class BranchComparisonRowDto
{
    public int BranchId { get; set; }
    public string BranchName { get; set; } = string.Empty;
    public int CompletedBookings { get; set; }
    public decimal ServiceRevenue { get; set; }
    public string FormattedServiceRevenue { get; set; } = "₱0.00";
    public decimal ProductRevenue { get; set; }
    public string FormattedProductRevenue { get; set; } = "₱0.00";
    public decimal GrandTotal { get; set; }
    public string FormattedGrandTotal { get; set; } = "₱0.00";
    public int ActiveBarbersCount { get; set; }
    public int LowStockCount { get; set; }
    public int FlaggedEquipmentCount { get; set; }
}

