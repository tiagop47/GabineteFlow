namespace GabineteFlow.Application.Dtos;

public sealed record XdEmployee(
    int Id,
    string Key,
    string Name,
    bool Inactive
);

public sealed record XdEmployeeMethodTotal(
    string MethodName,
    decimal Total
);

public sealed record XdEmployeeDailyTotal(
    int EmployeeId,
    string EmployeeName,
    decimal Total,
    IReadOnlyList<XdEmployeeMethodTotal> MethodTotals
);
