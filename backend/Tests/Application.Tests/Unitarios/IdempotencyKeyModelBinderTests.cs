using GabineteFlow.Api.Controllers;
using GabineteFlow.Domain.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Primitives;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class IdempotencyKeyModelBinderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(" Case-sensitive,key ")]
    public async Task Binds_the_exact_single_value_or_null_if_omitted(string? value)
    {
        var http = new DefaultHttpContext();
        if (value is not null)
        {
            http.Request.Headers["idempotency-key"] = value;
        }

        var context = new DefaultModelBindingContext
        {
            ActionContext = new ActionContext { HttpContext = http },
        };
        await new IdempotencyKeyModelBinder().BindModelAsync(context);

        Assert.True(context.Result.IsModelSet);
        Assert.Equal(value, (string?)context.Result.Model);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task Rejects_present_headers_with_no_value_empty_value_or_whitespace(string? value)
    {
        var http = new DefaultHttpContext();
        var values = value is null ? StringValues.Empty : new StringValues(value);
        // Insert directly into the request dictionary because HTTP clients can omit empty headers.
        Assert.True(http.Request.Headers.TryAdd("Idempotency-Key", values));
        Assert.True(http.Request.Headers.ContainsKey("Idempotency-Key"));
        var context = new DefaultModelBindingContext
        {
            ActionContext = new ActionContext { HttpContext = http },
        };

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new IdempotencyKeyModelBinder().BindModelAsync(context)
        );

        Assert.Equal("Idempotency-Key: indique entre 1 e 100 caracteres.", error.Message);
    }

    [Theory]
    [InlineData("same", "same")]
    [InlineData("", "valid")]
    public async Task Rejects_multiple_values_even_when_identical_or_empty(string first, string second)
    {
        var http = new DefaultHttpContext();
        http.Request.Headers["Idempotency-Key"] = new StringValues([first, second]);
        var context = new DefaultModelBindingContext
        {
            ActionContext = new ActionContext { HttpContext = http },
        };

        var error = await Assert.ThrowsAsync<DomainException>(() =>
            new IdempotencyKeyModelBinder().BindModelAsync(context)
        );

        Assert.Equal("Idempotency-Key: envie apenas um cabeçalho.", error.Message);
    }
}
