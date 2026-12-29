using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GabineteFlow.Hosting;

/// <summary>
///     MVC works out how to validate a record the first time it sees it, without a lock. Requests arriving
///     together right after startup can corrupt the mapping and fail inside MVC before reaching application
///     code (R14). Prepare both action parameters and runtime types, including nested records, before serving.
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
        {
            return 0;
        }

        var logger = provider.GetService<ILoggerFactory>()?.CreateLogger(typeof(MvcValidationWarmup));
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
        {
            Prepare(
                metadata.GetMetadataForParameter(parameter.ParameterInfo, parameter.ParameterType),
                metadata,
                validator,
                context,
                seen,
                logger
            );
        }

        return seen.Count;
    }

    private static void Prepare(
        ModelMetadata model,
        ModelMetadataProvider metadata,
        ObjectModelValidator validator,
        ActionContext context,
        HashSet<ModelMetadata> seen,
        ILogger? logger
    )
    {
        if (!seen.Add(model))
        {
            return;
        }

        if (model.ElementMetadata is not null)
        {
            Prepare(model.ElementMetadata, metadata, validator, context, seen, logger);
        }

        if (!model.IsComplexType || model.ModelType.IsAbstract || model.ModelType.IsInterface)
        {
            return;
        }

        Prepare(metadata.GetMetadataForType(model.ModelType), metadata, validator, context, seen, logger);
        if (model.BoundConstructor is not null)
        {
            context.ModelState.Clear();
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
                logger?.LogWarning(
                    "MVC validation warmup skipped model={ModelType} errorType={ErrorType}",
                    model.ModelType.Name,
                    ex.GetType().Name
                );
            }
        }

        foreach (var property in model.Properties)
        {
            Prepare(property, metadata, validator, context, seen, logger);
        }
    }
}
