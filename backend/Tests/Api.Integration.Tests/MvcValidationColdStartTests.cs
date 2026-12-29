using System.Collections.Concurrent;
using System.Reflection;
using GabineteFlow.Api.Controllers;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit.Abstractions;

namespace GabineteFlow.Api.Integration.Tests;

public sealed class MvcValidationColdStartTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Concurrent_first_validation_does_not_poison_record_metadata(bool warmup)
    {
        var id = Guid.Parse("e6b8a0f0-b185-4689-8683-7a733d697a74");
        var probes = new (ParameterInfo Parameter, object Model)[]
        {
            (
                Parameter<PatientPortalSessionController, OnlineBookingRequest>(
                    nameof(PatientPortalSessionController.SubmitRequest)
                ),
                new OnlineBookingRequest(
                    id,
                    null,
                    "2026-11-20T12:00:00+00:00",
                    "Pessoa Fictícia",
                    "912345678",
                    null,
                    true
                )
            ),
            (
                Parameter<SalesController, CreateSale>(nameof(SalesController.Create)),
                new CreateSale(default, [new SaleItem(id, 1)])
            ),
            (
                Parameter<AppointmentsController, ScheduleAppointment>(
                    nameof(AppointmentsController.Schedule)
                ),
                new ScheduleAppointment(id, id, id, "2026-11-20T12:00:00+00:00")
            ),
        };
        var workers = Math.Clamp(Environment.ProcessorCount * 2, 4, 8);
        const int iterations = 300;
        using var barrier = new Barrier(workers);
        var coldFailures = 0;
        var poisonedCaches = 0;
        for (var iteration = 0; iteration < iterations; iteration++)
        {
            var services = new ServiceCollection().AddLogging();
            services.AddControllers().AddApplicationPart(typeof(AppointmentsController).Assembly);
            await using var provider = services.BuildServiceProvider();
            if (warmup)
            {
                Assert.True(MvcValidationWarmup.Run(provider) > 50);
            }

            var metadata = (ModelMetadataProvider)provider.GetRequiredService<IModelMetadataProvider>();
            var validator = (ObjectModelValidator)provider.GetRequiredService<IObjectModelValidator>();
            var concurrentFailures = new ConcurrentQueue<Exception>();
            var tasks = Enumerable
                .Range(0, workers)
                .Select(worker =>
                    Task.Factory.StartNew(
                        () =>
                        {
                            for (var probe = 0; probe < probes.Length; probe++)
                            {
                                if (!barrier.SignalAndWait(TimeSpan.FromSeconds(30)))
                                {
                                    throw new TimeoutException(
                                        "The MVC validation workers did not reach the barrier."
                                    );
                                }

                                var failure = Record.Exception(() =>
                                    Validate(probes[probe], worker % 2 == 0)
                                );
                                if (failure is not null)
                                {
                                    concurrentFailures.Enqueue(failure);
                                }
                            }
                        },
                        CancellationToken.None,
                        TaskCreationOptions.LongRunning,
                        TaskScheduler.Default
                    )
                )
                .ToArray();
            await Task.WhenAll(tasks);
            var replayFailure = Record.Exception(() =>
            {
                foreach (var probe in probes)
                {
                    Validate(probe, true);
                    Validate(probe, false);
                }
            });
            if (!warmup && !concurrentFailures.IsEmpty)
            {
                Assert.All(concurrentFailures, AssertColdRace);
                coldFailures++;
                if (replayFailure is not null)
                {
                    AssertColdRace(replayFailure);
                    poisonedCaches++;
                }
            }
            else
            {
                Assert.True(
                    concurrentFailures.IsEmpty && replayFailure is null,
                    $"Warmup={warmup}, iteration={iteration + 1}, concurrent={concurrentFailures.FirstOrDefault()}, replay={replayFailure}"
                );
            }

            void Validate((ParameterInfo Parameter, object Model) probe, bool useParameter)
            {
                using var scope = provider.CreateScope();
                var context = new ActionContext(
                    new DefaultHttpContext { RequestServices = scope.ServiceProvider },
                    new RouteData(),
                    new ActionDescriptor()
                );
                if (useParameter)
                {
                    validator.Validate(
                        context,
                        null,
                        "",
                        probe.Model,
                        metadata.GetMetadataForParameter(probe.Parameter, probe.Parameter.ParameterType)
                    );
                }
                else
                {
                    validator.Validate(context, null, "", probe.Model);
                }

                Assert.True(context.ModelState.IsValid);
            }
        }

        output.WriteLine(
            $"Warmup={warmup}, iterations={iterations}, workers={workers}, cold failures={coldFailures}, poisoned caches={poisonedCaches}"
        );
    }

    private static void AssertColdRace(Exception exception)
    {
        var error = Assert.IsType<InvalidOperationException>(exception);
        Assert.StartsWith("No property found that maps to constructor parameter", error.Message);
    }

    private static ParameterInfo Parameter<TController, TModel>(string action)
    {
        return typeof(TController)
            .GetMethod(action)!
            .GetParameters()
            .Single(p => p.ParameterType == typeof(TModel));
    }
}
