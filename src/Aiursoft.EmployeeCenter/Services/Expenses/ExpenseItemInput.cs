using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Services.Expenses;

public sealed record ExpenseTransportInput(string Origin, string Destination, ExpenseTransportMode Mode);

public sealed record ExpenseLodgingInput(
    DateTime CheckInDate,
    DateTime CheckOutDate,
    string City,
    string HotelName,
    string? CityCode = null);

public sealed record ExpenseMealInput(
    string MealType,
    int AttendeeCount,
    string? BusinessPurpose,
    string? DiningLocation);

public sealed record ExpensePrivateCarInput(
    string Origin,
    string Destination,
    decimal DistanceKm,
    decimal RatePerKm,
    string? VehiclePlate);

public sealed record ExpenseFuelInput(
    string Origin,
    string Destination,
    decimal DistanceKm);

public sealed record ExpenseTollInput(
    string Origin,
    string Destination);

public sealed record ExpenseParkingInput(
    string ParkingLocation,
    DateTime? ParkingStartedAt,
    DateTime? ParkingEndedAt);

public sealed record ExpenseRideHailingInput(
    string PickupLocation,
    string DropoffLocation);

public sealed record ExpenseDynamicFieldInput(long DefinitionId, string? Value);

public sealed record ExpenseItemDetailsInput(
    ExpenseLodgingInput? Lodging = null,
    ExpenseMealInput? Meal = null,
    ExpensePrivateCarInput? PrivateCar = null,
    ExpenseRideHailingInput? RideHailing = null,
    IReadOnlyCollection<ExpenseDynamicFieldInput>? DynamicFields = null,
    ExpenseFuelInput? Fuel = null,
    ExpenseTollInput? Toll = null,
    ExpenseParkingInput? Parking = null,
    ExpenseTransportInput? Transport = null);

public static class ExpenseItemDetailValidator
{
    public static void Validate(string categoryCode, ExpenseItemDetailsInput? details)
    {
        if (!ExpenseCategoryCodes.IsSupportedNewCategory(categoryCode))
            throw new InvalidOperationException("Select a supported expense category.");
        var category = categoryCode.Trim();
        var typedCount = new object?[]
        {
            details?.Lodging, details?.Meal, details?.PrivateCar, details?.RideHailing,
            details?.Fuel, details?.Toll, details?.Parking, details?.Transport
        }.Count(value => value != null);
        var requiresTypedDetail = category is ExpenseCategoryCodes.Lodging or ExpenseCategoryCodes.Meal or
            ExpenseCategoryCodes.PrivateCar or ExpenseCategoryCodes.RideHailing or ExpenseCategoryCodes.Fuel or
            ExpenseCategoryCodes.Toll or ExpenseCategoryCodes.Parking or ExpenseCategoryCodes.Transport;
        if (category == ExpenseCategoryCodes.Transport && (typedCount != 1 || details?.Transport == null))
            throw new InvalidOperationException("Transport requires origin, destination and a valid transport mode.");
        if (requiresTypedDetail && typedCount != 1) throw new InvalidOperationException($"The {category} category requires exactly its matching typed detail.");
        if (!requiresTypedDetail && typedCount != 0) throw new InvalidOperationException("Typed expense details are only valid for their matching category.");
        if (details?.Transport != null)
        {
            if (category != ExpenseCategoryCodes.Transport) throw new InvalidOperationException("Transport details require the Transport category.");
            if (string.IsNullOrWhiteSpace(details.Transport.Origin) || details.Transport.Origin.Trim().Length > 200)
                throw new InvalidOperationException("Transport origin is required and limited to 200 characters.");
            if (string.IsNullOrWhiteSpace(details.Transport.Destination) || details.Transport.Destination.Trim().Length > 200)
                throw new InvalidOperationException("Transport destination is required and limited to 200 characters.");
            if (!Enum.IsDefined(details.Transport.Mode))
                throw new InvalidOperationException("Select a valid transport mode.");
        }
        if (details?.Lodging != null)
        {
            if (category != ExpenseCategoryCodes.Lodging) throw new InvalidOperationException("Lodging details require the Lodging category.");
            var lodging = details.Lodging;
            if (lodging.CheckInDate.Date != lodging.CheckInDate || lodging.CheckOutDate.Date != lodging.CheckOutDate ||
                (lodging.CheckOutDate.Date - lodging.CheckInDate.Date).Days is <= 0 or > 365)
                throw new InvalidOperationException("Lodging must contain between 1 and 365 whole nights.");
            Required(lodging.City, 100, "city"); Required(lodging.HotelName, 200, "hotel name");
        }
        if (details?.Meal != null)
        {
            if (category != ExpenseCategoryCodes.Meal) throw new InvalidOperationException("Meal details require the Meal category.");
            if (!ExpenseMealNatureCodes.IsSupported(details.Meal.MealType))
                throw new InvalidOperationException("Select a supported meal business nature.");
            if (details.Meal.AttendeeCount is <= 0 or > 10000) throw new InvalidOperationException("Meal attendee count is invalid.");
            Required(details.Meal.BusinessPurpose ?? string.Empty, 500, "business purpose");
            Required(details.Meal.DiningLocation ?? string.Empty, 200, "dining location");
        }
        if (details?.PrivateCar != null)
        {
            if (category != ExpenseCategoryCodes.PrivateCar) throw new InvalidOperationException("Private-car details require the PrivateCar category.");
            Required(details.PrivateCar.Origin, 200, "origin"); Required(details.PrivateCar.Destination, 200, "destination");
            PositiveDistance(details.PrivateCar.DistanceKm, "Private-car distance");
            if (details.PrivateCar.RatePerKm is <= 0 or > 10000)
                throw new InvalidOperationException("Private-car rate must be positive and within supported limits.");
            Optional(details.PrivateCar.VehiclePlate, 30, "vehicle plate");
        }
        if (details?.Fuel != null)
        {
            if (category != ExpenseCategoryCodes.Fuel) throw new InvalidOperationException("Fuel details require the Fuel category.");
            Required(details.Fuel.Origin, 200, "fuel origin"); Required(details.Fuel.Destination, 200, "fuel destination");
            PositiveDistance(details.Fuel.DistanceKm, "Fuel distance");
        }
        if (details?.Toll != null)
        {
            if (category != ExpenseCategoryCodes.Toll) throw new InvalidOperationException("Toll details require the Toll category.");
            Required(details.Toll.Origin, 200, "toll origin"); Required(details.Toll.Destination, 200, "toll destination");
        }
        if (details?.Parking != null)
        {
            if (category != ExpenseCategoryCodes.Parking) throw new InvalidOperationException("Parking details require the Parking category.");
            Required(details.Parking.ParkingLocation, 200, "parking location");
            if (details.Parking.ParkingStartedAt.HasValue != details.Parking.ParkingEndedAt.HasValue ||
                details.Parking.ParkingEndedAt < details.Parking.ParkingStartedAt)
                throw new InvalidOperationException("Parking start and end times must both be supplied, with end at or after start.");
        }
        if (details?.RideHailing != null)
        {
            if (category != ExpenseCategoryCodes.RideHailing) throw new InvalidOperationException("Ride-hailing details require the RideHailing category.");
            Required(details.RideHailing.PickupLocation, 200, "pickup location"); Required(details.RideHailing.DropoffLocation, 200, "dropoff location");
        }
        if ((details?.DynamicFields?.Count ?? 0) > 0 && category != ExpenseCategoryCodes.ProjectPurchase)
            throw new InvalidOperationException("Dynamic purchase values require the ProjectPurchase category.");
        if (details?.DynamicFields?.Select(value => value.DefinitionId).Distinct().Count() != details?.DynamicFields?.Count)
            throw new InvalidOperationException("A dynamic expense field can only be supplied once.");
    }

    private static void PositiveDistance(decimal value, string name)
    {
        if (value is <= 0 or > 100000 || decimal.Round(value, 4) != value)
            throw new InvalidOperationException($"{name} must be positive, at most 100000 km, and have at most four decimal places.");
    }

    private static void Required(string value, int maxLength, string name)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maxLength) throw new InvalidOperationException($"Expense {name} is required and limited to {maxLength} characters.");
    }

    private static void Optional(string? value, int maxLength, string name)
    {
        if (value?.Trim().Length > maxLength) throw new InvalidOperationException($"Expense {name} is limited to {maxLength} characters.");
    }
}
