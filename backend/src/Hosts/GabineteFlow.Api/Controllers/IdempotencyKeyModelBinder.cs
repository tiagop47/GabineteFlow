using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace GabineteFlow.Api.Controllers;

public sealed class IdempotencyKeyModelBinder : IModelBinder
{
    public Task BindModelAsync(ModelBindingContext bindingContext)
    {
        if (!bindingContext.HttpContext.Request.Headers.TryGetValue("Idempotency-Key", out var values))
        {
            bindingContext.Result = ModelBindingResult.Success(null);
            return Task.CompletedTask;
        }

        if (values.Count > 1)
        {
            throw new DomainException("Idempotency-Key: envie apenas um cabeçalho.");
        }

        var key = values.Count == 1 ? values[0] : null;
        if (string.IsNullOrWhiteSpace(key))
        {
            throw new DomainException("Idempotency-Key: indique entre 1 e 100 caracteres.");
        }

        // Preserve the supplied key for application-level normalization and validation.
        bindingContext.Result = ModelBindingResult.Success(key);
        return Task.CompletedTask;
    }
}
