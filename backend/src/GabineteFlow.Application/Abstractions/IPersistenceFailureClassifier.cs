namespace GabineteFlow.Application.Abstractions;

public enum PersistenceFailure
{
    None,
    Transient,
    Concurrency,
    Constraint,
}

public interface IPersistenceFailureClassifier
{
    PersistenceFailure Classify(Exception error);
}
