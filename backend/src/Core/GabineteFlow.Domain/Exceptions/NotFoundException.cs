namespace GabineteFlow.Domain.Exceptions;

public sealed class NotFoundException(string message) : Exception(message)
{
    public NotFoundException()
        : this("Registo não encontrado.") { }
}
