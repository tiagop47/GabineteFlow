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

namespace GabineteFlow.Admin.Core.Hosting;

/// <summary>
/// MVC works out how to validate a record the first time it sees it, without a lock. Requests arriving
/// together right after startup can corrupt the mapping and fail inside MVC before reaching application
/// code (R14). Prepare both action parameters and runtime types, including nested records, before serving.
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
                metadata,
                validator,
                context,
                seen
            );
        return seen.Count;
    }

    private static void Prepare(
        ModelMetadata model,
        ModelMetadataProvider metadata,
        ObjectModelValidator validator,
        ActionContext context,
        HashSet<ModelMetadata> seen
    )
    {
        if (!seen.Add(model))
            return;
        if (model.ElementMetadata is not null)
            Prepare(model.ElementMetadata, metadata, validator, context, seen);
        if (!model.IsComplexType || model.ModelType.IsAbstract || model.ModelType.IsInterface)
            return;
        Prepare(metadata.GetMetadataForType(model.ModelType), metadata, validator, context, seen);
        if (model.BoundConstructor is not null)
        {
            context.ModelState.Clear();
            validator.Validate(
                context,
                null,
                "",
                RuntimeHelpers.GetUninitializedObject(model.ModelType),
                model
            );
        }
        foreach (var property in model.Properties)
            Prepare(property, metadata, validator, context, seen);
    }
}
