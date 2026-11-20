namespace GabineteFlow.Domain.Exceptions;

public sealed class StaleVersionException() : Exception("O registo foi alterado. Atualize antes de guardar.");
