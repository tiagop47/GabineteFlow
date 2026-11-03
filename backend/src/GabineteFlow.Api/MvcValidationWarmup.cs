using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;

namespace GabineteFlow.Api;

/// <summary>
/// MVC works out how to validate a record the first time it sees it, without a lock. Requests arriving
/// together right after startup could get different results and fail with a 500 inside MVC, before any
/// application code (R14). Validating every request type once, before serving, closes that window.
/// </summary>
public static class MvcValidationWarmup
{
    /// <returns>How many request models were prepared.</returns>
    public static int Run(IServiceProvider services)
    {
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;
        if (
            provider.GetService<IModelMetadataProvider>() is not ModelMetadataProvider metadata
            || provider.GetService<IObjectModelValidator>() is not ObjectModelValidator validator
        )
            return 0;

        var context = new ActionContext(
            new DefaultHttpContext { RequestServices = provider },
            new RouteData(),
            new ActionDescriptor()
        );
        var seen = new HashSet<ModelMetadata>();
        var parameters = provider
            .GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.SelectMany(action => action.Parameters)
            .OfType<ControllerParameterDescriptor>();
        foreach (var parameter in parameters)
            Prepare(
                metadata.GetMetadataForParameter(parameter.ParameterInfo, parameter.ParameterType),
                validator,
                context,
                seen
            );
        return seen.Count;
    }

    private static void Prepare(
        ModelMetadata model,
        ObjectModelValidator validator,
        ActionContext context,
        HashSet<ModelMetadata> seen
    )
    {
        if (!seen.Add(model))
            return;
        if (model.ElementMetadata is not null)
            Prepare(model.ElementMetadata, validator, context, seen);
        if (!model.IsComplexType || model.ModelType.IsAbstract || model.ModelType.IsInterface)
            return;
        if (model.BoundConstructor is not null)
        {
            try
            {
                validator.Validate(
                    context,
                    null,
                    "",
                    RuntimeHelpers.GetUninitializedObject(model.ModelType),
                    model
                );
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Only a preparation: an empty instance may fail a validator, and the real request decides.
            }
        }
        foreach (var property in model.Properties)
            Prepare(property, validator, context, seen);
    }
}
