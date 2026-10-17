namespace GabineteFlow.Domain.Exceptions;

public sealed class StaleVersionException()
    : Exception("A marcação foi alterada. Atualize antes de guardar.");
