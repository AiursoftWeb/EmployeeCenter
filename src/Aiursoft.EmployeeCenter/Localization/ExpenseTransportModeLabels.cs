using Aiursoft.EmployeeCenter.Entities;

namespace Aiursoft.EmployeeCenter.Localization;

public static class ExpenseTransportModeLabels
{
    public static string Key(ExpenseTransportMode mode) => mode switch
    {
        ExpenseTransportMode.HighSpeedRail => "High-speed rail / EMU",
        ExpenseTransportMode.ConventionalRail => "Conventional train",
        ExpenseTransportMode.Airplane => "Airplane",
        ExpenseTransportMode.Coach => "Long-distance coach",
        ExpenseTransportMode.Bus => "Public bus",
        ExpenseTransportMode.Subway => "Metro",
        ExpenseTransportMode.Ferry => "Ferry",
        ExpenseTransportMode.Other => "Other transport",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}
