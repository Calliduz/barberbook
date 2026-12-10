using BarberBook.Web.Common;

namespace BarberBook.Web.Models.Admin;

public class CreateServiceRequest
{
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "Hair";
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int DurationMinutes { get; set; }
}

public class UpdateServiceRequest
{
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "Hair";
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int DurationMinutes { get; set; }
}

public class AdminServiceItemDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "Hair";
    public string? Description { get; set; }
    public decimal Price { get; set; }
    public int DurationMinutes { get; set; }
    public bool IsActive { get; set; }
    public int CompletedBookingsCount { get; set; }
}

public class ServiceListViewModel
{
    public List<AdminServiceItemDto> Items { get; set; } = new();
    public int TotalCount { get; set; }
    public int TotalActiveCount { get; set; }
    public int TotalCompletedBookingsCount { get; set; }
    public decimal AveragePrice { get; set; }
    public string FormattedAveragePrice => FormattingHelpers.FormatPeso(AveragePrice);
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 10;
    public int TotalPages => (int)Math.Ceiling((double)TotalCount / PageSize);
    public string? SearchQuery { get; set; }
    public string StatusFilter { get; set; } = "all"; // all, active, inactive
    public string? CategoryFilter { get; set; }
    public List<string> Categories { get; set; } = new();
}

