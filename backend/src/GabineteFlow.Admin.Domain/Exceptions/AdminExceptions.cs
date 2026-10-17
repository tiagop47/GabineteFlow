namespace GabineteFlow.Admin.Domain.Exceptions;

public class AdminDomainException(string message) : Exception(message);

public sealed class SubscriptionSuspendedException(string message = "A subscrição da organização encontra-se suspensa.")
    : AdminDomainException(message);

public sealed class SubscriptionLimitExceededException(string message = "O limite contratado de contas ativas foi atingido.")
    : AdminDomainException(message);

public sealed class AdminNotFoundException(string message = "Registo administrativo não encontrado.")
    : AdminDomainException(message);

public sealed class AdminConflictException(string message)
    : AdminDomainException(message);
