using System.Reflection;
using System.Security.Claims;
using GabineteFlow.Api;
using GabineteFlow.Api.Controllers;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Scheduling.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class EmployeePermissionTests
{
    [Fact]
    public async Task New_get_action_in_appointments_is_not_implicitly_authorized_for_employees()
    {
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, "employee"),
                        new Claim(ClaimTypes.Role, "Practitioner"),
                    ],
                    "test"
                )
            ),
        };
        http.Request.Method = "GET";
        var descriptor = new ControllerActionDescriptor
        {
            ControllerName = "Appointments",
            ControllerTypeInfo = typeof(AppointmentsController).GetTypeInfo(),
            ActionName = "NewSensitiveExport",
            MethodInfo = typeof(EmployeePermissionTests).GetMethod(
                nameof(NewSensitiveExport),
                BindingFlags.NonPublic | BindingFlags.Static
            )!,
        };
        var context = new ActionExecutingContext(
            new ActionContext(http, new RouteData(), descriptor, new ModelStateDictionary()),
            [],
            new Dictionary<string, object?>(),
            new object()
        );
        // Unmarked endpoints must be rejected before any data/profile lookup.
        var filter = new EmployeeAccessFilter(
            null!,
            new ClinicContext(Guid.NewGuid(), "employee"),
            new AgendaAccessContext()
        );
        await filter.OnActionExecutionAsync(
            context,
            () => throw new InvalidOperationException("Unauthorized action executed.")
        );
        Assert.IsType<ForbidResult>(context.Result);
    }

    private static void NewSensitiveExport() { }

    [Theory]
    [InlineData("Production", false)]
    [InlineData("Development", true)]
    public async Task Removed_demo_command_is_rejected_before_initialization(string environment, bool tenancy)
    {
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = environment }
        );
        builder.Configuration["Tenancy:Enabled"] = tenancy.ToString();
        builder.Configuration["Setup:InitializeOnStart"] = "true";
        await using var app = builder.Build();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            app.ExecuteCliCommandsAsync(["--seed-demo"])
        );
        Assert.Contains("--seed-demo", error.Message);
    }
}
