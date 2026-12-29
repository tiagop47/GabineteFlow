using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace GabineteFlow.Hosting;

public static class HttpProblems
{
    public const string CorrelationHeader = "X-Correlation-Id";

    public static IMvcBuilder AddHttpProblems(this IMvcBuilder mvc)
    {
        mvc.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context => AddTrace(context.HttpContext, context.ProblemDetails)
        );
        mvc.AddMvcOptions(options => options.Filters.Add(new ProblemTraceFilter()));
        return mvc.ConfigureApiBehaviorOptions(options =>
            options.InvalidModelStateResponseFactory = context =>
            {
                // Binding messages and JSON paths may contain CLR types and arbitrary input.
                var problem = new ValidationProblemDetails(
                    new Dictionary<string, string[]>
                    {
                        [""] = ["Verifique os campos obrigatórios e o formato dos valores."],
                    }
                )
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Os dados do pedido são inválidos.",
                };
                return new BadRequestObjectResult(problem) { ContentTypes = { "application/problem+json" } };
            }
        );
    }

    public static void UseRequestCorrelation(this IApplicationBuilder app)
    {
        app.Use(
            (context, next) =>
            {
                context.Response.OnStarting(() =>
                {
                    context.Response.Headers[CorrelationHeader] = context.TraceIdentifier;
                    return Task.CompletedTask;
                });
                return next(context);
            }
        );
    }

    public static Task WriteAsync(
        HttpContext context,
        int status,
        string? title = null,
        string? detail = null,
        string? code = null
    )
    {
        var extensions = new Dictionary<string, object?> { ["traceId"] = context.TraceIdentifier };
        if (code is not null)
        {
            extensions["code"] = code;
        }

        context.Response.Headers[CorrelationHeader] = context.TraceIdentifier;
        return Results
            .Problem(
                statusCode: status,
                title: title ?? Title(status),
                detail: detail,
                extensions: extensions
            )
            .ExecuteAsync(context);
    }

    public static string Title(int status)
    {
        return status switch
        {
            400 => "Pedido inválido.",
            401 => "É necessário iniciar sessão.",
            403 => "Não tem permissão para esta ação.",
            404 => "Recurso não encontrado.",
            405 => "Método não permitido.",
            409 => "A operação entrou em conflito com o estado atual dos dados.",
            412 => "O registo foi alterado. Atualize os dados antes de continuar.",
            413 => "O pedido excede o tamanho máximo permitido.",
            415 => "Formato do pedido não suportado.",
            429 => "Demasiadas tentativas. Aguarde e tente novamente.",
            503 => "O serviço está temporariamente indisponível. Tente novamente.",
            _ => "Não foi possível concluir o pedido.",
        };
    }

    private static void AddTrace(HttpContext context, ProblemDetails problem)
    {
        if (
            problem.Status is int status
            && (
                problem.Title == ReasonPhrases.GetReasonPhrase(status)
                || problem.Title == "An error occurred while processing your request."
            )
        )
        {
            problem.Title = Title(status);
        }

        problem.Extensions["traceId"] = context.TraceIdentifier;
        context.Response.Headers[CorrelationHeader] = context.TraceIdentifier;
    }

    private sealed class ProblemTraceFilter : IAlwaysRunResultFilter
    {
        public void OnResultExecuting(ResultExecutingContext context)
        {
            if (context.Result is ObjectResult { Value: ProblemDetails problem } result)
            {
                AddTrace(context.HttpContext, problem);
                if (result.ContentTypes.Count == 0)
                {
                    result.ContentTypes.Add("application/problem+json");
                }
            }
        }

        public void OnResultExecuted(ResultExecutedContext context) { }
    }
}
