using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Aiursoft.EmployeeCenter.Entities;

public static class ExpenseCategoryCodes
{
    public const string Transport = "Transport";
    public const string Lodging = "Lodging";
    public const string Meal = "Meal";
    public const string PrivateCar = "PrivateCar";
    public const string Fuel = "Fuel";
    public const string Toll = "Toll";
    public const string Parking = "Parking";
    public const string RideHailing = "RideHailing";
    public const string ProjectPurchase = "ProjectPurchase";
    public const string Other = "Other";

    public static readonly IReadOnlyList<string> SupportedNewCategories =
    [
        Transport, Lodging, Meal, PrivateCar, Fuel, Toll, Parking, RideHailing, ProjectPurchase, Other
    ];

    public static bool IsSupportedNewCategory(string? categoryCode) =>
        !string.IsNullOrWhiteSpace(categoryCode) && SupportedNewCategories.Contains(categoryCode.Trim(), StringComparer.Ordinal);

    public static string GetDisplayLabel(string categoryCode) => categoryCode switch
    {
        PrivateCar => "Private Car Mileage Allowance",
        RideHailing => "Ride Hailing",
        ProjectPurchase => "Project Purchase",
        _ => categoryCode
    };
}

public static class ExpenseStandardPolicy
{
    public static bool IsSupportedBasis(string? categoryCode, ExpenseLimitBasis limitBasis) =>
        ExpenseCategoryCodes.IsSupportedNewCategory(categoryCode) && limitBasis switch
        {
            ExpenseLimitBasis.PerItem => true,
            ExpenseLimitBasis.PerNight => categoryCode == ExpenseCategoryCodes.Lodging,
            ExpenseLimitBasis.PerAttendee => categoryCode == ExpenseCategoryCodes.Meal,
            ExpenseLimitBasis.PerKilometre => categoryCode == ExpenseCategoryCodes.PrivateCar,
            _ => false
        };
}

public static class ExpenseMealNatureCodes
{
    public const string ClientBusinessMeal = "ClientBusinessMeal";
    public const string EmployeeWorkingMeal = "EmployeeWorkingMeal";
    public const string TravelMeal = "TravelMeal";
    public const string OvertimeMeal = "OvertimeMeal";
    public const string Other = "Other";

    private static readonly HashSet<string> Supported = new(StringComparer.Ordinal)
    {
        ClientBusinessMeal, EmployeeWorkingMeal, TravelMeal, OvertimeMeal, Other
    };

    public static bool IsSupported(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Supported.Contains(value.Trim());

    public static string GetDisplayLabel(string? value) => value switch
    {
        ClientBusinessMeal => "Client Business Meal",
        EmployeeWorkingMeal => "Employee Working Meal",
        TravelMeal => "Travel Meal",
        OvertimeMeal => "Overtime Meal",
        Other => "Other",
        _ => value ?? string.Empty
    };
}

public class ExpenseTransportDetail
{
    [Key, ForeignKey(nameof(ExpenseItem))] public long ExpenseItemId { get; set; }
    public ExpenseItem? ExpenseItem { get; set; }
    [Required, MaxLength(200)] public required string Origin { get; set; }
    [Required, MaxLength(200)] public required string Destination { get; set; }
    public ExpenseTransportMode Mode { get; set; }
}

public class ExpenseLodgingDetail
{
    [Key, ForeignKey(nameof(ExpenseItem))] public long ExpenseItemId { get; set; }
    public ExpenseItem? ExpenseItem { get; set; }
    public DateTime CheckInDate { get; set; }
    public DateTime CheckOutDate { get; set; }
    public int NightCount { get; set; }
    [Required, MaxLength(100)] public required string City { get; set; }
    [MaxLength(6)] public string? CityCode { get; set; }
    [MaxLength(100)] public string? CityProvince { get; set; }
    public bool CityNeedsNormalization { get; set; }
    [Required, MaxLength(200)] public required string HotelName { get; set; }
}

public class ExpenseMealDetail
{
    [Key, ForeignKey(nameof(ExpenseItem))] public long ExpenseItemId { get; set; }
    public ExpenseItem? ExpenseItem { get; set; }
    [Required, MaxLength(50)] public required string MealType { get; set; }
    public int AttendeeCount { get; set; }
    [MaxLength(500)] public string? BusinessPurpose { get; set; }
    [MaxLength(200)] public string? DiningLocation { get; set; }
}

public class ExpensePrivateCarDetail
{
    [Key, ForeignKey(nameof(ExpenseItem))] public long ExpenseItemId { get; set; }
    public ExpenseItem? ExpenseItem { get; set; }
    [Required, MaxLength(200)] public required string Origin { get; set; }
    [Required, MaxLength(200)] public required string Destination { get; set; }
    public decimal DistanceKm { get; set; }
    public decimal RatePerKm { get; set; }
    [MaxLength(30)] public string? VehiclePlate { get; set; }
}

public class ExpenseFuelDetail
{
    [Key, ForeignKey(nameof(ExpenseItem))] public long ExpenseItemId { get; set; }
    public ExpenseItem? ExpenseItem { get; set; }
    public decimal TaxRate { get; set; }
    [Required, MaxLength(200)] public required string Origin { get; set; }
    [Required, MaxLength(200)] public required string Destination { get; set; }
    public decimal DistanceKm { get; set; }
}

public class ExpenseTollDetail
{
    [Key, ForeignKey(nameof(ExpenseItem))] public long ExpenseItemId { get; set; }
    public ExpenseItem? ExpenseItem { get; set; }
    [Required, MaxLength(200)] public required string Origin { get; set; }
    [Required, MaxLength(200)] public required string Destination { get; set; }
    [MaxLength(200)] public string? RouteOrTollStation { get; set; }
}

public class ExpenseParkingDetail
{
    [Key, ForeignKey(nameof(ExpenseItem))] public long ExpenseItemId { get; set; }
    public ExpenseItem? ExpenseItem { get; set; }
    [Required, MaxLength(200)] public required string ParkingLocation { get; set; }
    public DateTime? ParkingStartedAt { get; set; }
    public DateTime? ParkingEndedAt { get; set; }
}

public class ExpenseRideHailingDetail
{
    [Key, ForeignKey(nameof(ExpenseItem))] public long ExpenseItemId { get; set; }
    public ExpenseItem? ExpenseItem { get; set; }
    [Required, MaxLength(200)] public required string PickupLocation { get; set; }
    [Required, MaxLength(200)] public required string DropoffLocation { get; set; }
    public DateTime? TripStartedAt { get; set; }
    public DateTime? TripEndedAt { get; set; }
    public decimal? DistanceKm { get; set; }
}
