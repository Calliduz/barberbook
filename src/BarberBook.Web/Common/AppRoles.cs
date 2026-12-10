namespace BarberBook.Web.Common;

public static class AppRoles
{
    public const string Owner = "Owner";
    public const string Admin = "Admin";
    public const string Manager = "Manager";
    public const string Barber = "Barber";
    public const string Customer = "Customer";

    /// <summary>
    /// Roles allowed to access the management portal (Owner, Admin, Manager).
    /// </summary>
    public const string Management = "Owner,Admin,Manager";

    /// <summary>
    /// Brand-wide roles that are not scoped to a single branch (Owner, Admin).
    /// </summary>
    public const string BrandWide = "Owner,Admin";

    /// <summary>
    /// Management roles plus Barbers (used on shared reporting endpoints).
    /// </summary>
    public const string ManagementAndBarber = "Owner,Admin,Manager,Barber";
}
