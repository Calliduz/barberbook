using BarberBook.Web.Common;

namespace BarberBook.Web.Models.Admin;

public class CreateManagerRequest
{
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public string Password { get; set; } = string.Empty;
    public int BranchId { get; set; }
}

public class UpdateManagerRequest
{
    public string FullName { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public int BranchId { get; set; }
}

public class AdminManagerItemDto
{
    public int Id { get; set; }
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string? PhoneNumber { get; set; }
    public int? BranchId { get; set; }
    public string? BranchName { get; set; }
    public bool IsActive { get; set; }
    public string CreatedAtFormatted { get; set; } = string.Empty;
}

public class ManagerListViewModel
{
    public List<AdminManagerItemDto> Items { get; set; } = new();
    public List<BranchOptionDto> Branches { get; set; } = new();
    public int TotalCount { get; set; }
    public int TotalActiveCount { get; set; }
    public string? SearchQuery { get; set; }
    public string StatusFilter { get; set; } = "all";
}
