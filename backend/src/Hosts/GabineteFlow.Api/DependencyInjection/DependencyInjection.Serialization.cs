using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using GabineteFlow.Api.Team;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Hosting;

namespace GabineteFlow.Api;

public static partial class DependencyInjection
{
    public static void AddControllersAndSerialization(this WebApplicationBuilder builder)
    {
        builder.Services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));
        builder.Services.AddOpenApi();
        builder
            .Services.AddControllers(options => options.Filters.Add<EmployeeAccessFilter>())
            .AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions))
            .AddHttpProblems();
    }

    private static void ConfigureJson(JsonSerializerOptions options)
    {
        options.UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow;
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        options.NumberHandling = JsonNumberHandling.AllowReadingFromString;
        options.TypeInfoResolver = (
            options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver()
        ).WithAddedModifier(type =>
        {
            if (type.Type == typeof(AppointmentResponse))
            {
                type.PolymorphismOptions = new JsonPolymorphismOptions
                {
                    DerivedTypes =
                    {
                        new JsonDerivedType(typeof(AppointmentView)),
                        new JsonDerivedType(typeof(PersonalAppointmentView)),
                    },
                };
            }
            else if (type.Type == typeof(AppointmentDetailsResponse))
            {
                type.PolymorphismOptions = new JsonPolymorphismOptions
                {
                    DerivedTypes =
                    {
                        new JsonDerivedType(typeof(AppointmentDetails)),
                        new JsonDerivedType(typeof(PersonalAppointmentDetails)),
                    },
                };
            }
        });
    }
}
