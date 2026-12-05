using NodaTime;

namespace BarberBook.Data.Entities;

public class DailyCashCount
{
    public int Id { get; set; }
    public LocalDate Date { get; set; }
    public int? BranchId { get; set; }
    public Branch? Branch { get; set; }
    public decimal ExpectedCash { get; set; }
    public decimal ActualCashCounted { get; set; }
    public decimal Variance { get; set; }
    public string? Notes { get; set; }
    public int? RecordedById { get; set; }
    public ApplicationUser? RecordedBy { get; set; }
    public Instant RecordedAt { get; set; }
}
