namespace GabineteFlow.Application.Abstractions;

/// <summary>
///     Provides a persisted HMAC key for XD customer sync preview/confirm plan tokens so tokens stay
///     valid across restarts and across API instances sharing key storage.
/// </summary>
public interface IXdSyncPlanKeyProvider
{
    byte[] GetKey();
}
