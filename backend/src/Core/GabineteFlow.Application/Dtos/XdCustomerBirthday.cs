namespace GabineteFlow.Application.Dtos;

public sealed record XdCustomerBirthday(string CustomerKey, DateOnly? BirthDate, int CustomerId = 0);
