using System.IO;
using System.Text.Json;
using GabineteFlow.Admin.Api.Middleware;
using GabineteFlow.Admin.Core.Abstractions;
using GabineteFlow.Admin.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace GabineteFlow.Admin.Tests.Middleware;

public sealed class AdminExceptionHandlerTests
{
    private readonly Mock<IPlatformErrorService> errorService = new();
    private readonly AdminExceptionHandler handler;

    public AdminExceptionHandlerTests()
    {
        handler = new(NullLogger<AdminExceptionHandler>.Instance);
    }

    [Theory]
    [InlineData(typeof(AdminNotFoundException), StatusCodes.Status404NotFound)]
    [InlineData(typeof(AdminConflictException), StatusCodes.Status409Conflict)]
    [InlineData(typeof(SubscriptionLimitExceededException), StatusCodes.Status409Conflict)]
    [InlineData(typeof(AdminDomainException), StatusCodes.Status400BadRequest)]
    [InlineData(typeof(InvalidOperationException), StatusCodes.Status500InternalServerError)]
    public async Task Handler_maps_known_exceptions_to_correct_status_codes(
        Type exceptionType,
        int expectedStatus
    )
    {
        using var services = new ServiceCollection().AddSingleton(errorService.Object).BuildServiceProvider();
        var context = new DefaultHttpContext();
        context.RequestServices = services;
        context.Response.Body = new MemoryStream();

        Exception ex = exceptionType switch
        {
            _ when exceptionType == typeof(AdminNotFoundException) => new AdminNotFoundException(
                "Item não encontrado"
            ),
            _ when exceptionType == typeof(AdminConflictException) => new AdminConflictException("Conflito"),
            _ when exceptionType == typeof(SubscriptionLimitExceededException) =>
                new SubscriptionLimitExceededException("Limite"),
            _ when exceptionType == typeof(AdminDomainException) => new AdminDomainException(
                "Invariante violada"
            ),
            _ => new InvalidOperationException("Falha interna qualquer"),
        };

        var handled = await handler.TryHandleAsync(context, ex, default);

        Assert.True(handled);
        Assert.Equal(expectedStatus, context.Response.StatusCode);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var doc = await JsonDocument.ParseAsync(context.Response.Body);
        var root = doc.RootElement;

        Assert.Equal(expectedStatus, root.GetProperty("status").GetInt32());
        Assert.True(root.TryGetProperty("title", out _));
        Assert.True(root.TryGetProperty("detail", out _));
        Assert.True(root.TryGetProperty("traceId", out _));

        if (expectedStatus == StatusCodes.Status500InternalServerError)
        {
            Assert.Equal(
                "Ocorreu um erro interno inesperado no processamento da operação.",
                root.GetProperty("detail").GetString()
            );
        }
    }

    [Fact]
    public async Task Concurrency_exception_maps_to_409_with_safe_message()
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var ex = new DbUpdateConcurrencyException("Erro interno de concorrência com nomes de tabelas");
        var handled = await handler.TryHandleAsync(context, ex, default);

        Assert.True(handled);
        Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var doc = await JsonDocument.ParseAsync(context.Response.Body);
        var detail = doc.RootElement.GetProperty("detail").GetString();
        Assert.Equal("O registo foi alterado concorrentemente. Atualize e tente novamente.", detail);
    }
}
