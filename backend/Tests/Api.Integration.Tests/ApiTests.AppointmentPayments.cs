using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace GabineteFlow.Api.Integration.Tests;

public sealed partial class ApiTests
{
    [PostgresTheory]
    [InlineData("cancel")]
    [InlineData("reschedule")]
    public async Task Cash_payment_invalidates_the_appointment_version_used_by_agenda_actions(string action)
    {
        var seed = await Seed();
        using var client = seed.Client;
        var appointment = await Created(
            await Send(
                client,
                "/api/appointments",
                Booking(seed.Patient, seed.Service, seed.Practitioner),
                Guid.NewGuid().ToString()
            )
        );
        var payment = new
        {
            appointmentId = appointment,
            patientId = seed.Patient,
            type = "Income",
            method = "Cash",
            amount = 35,
            description = "Recebimento da consulta",
        };
        var key = Guid.NewGuid().ToString();
        using var receipt = await Send(client, "/api/cash-register/movements", payment, key);
        Assert.Equal(HttpStatusCode.Created, receipt.StatusCode);

        using var replay = await Send(client, "/api/cash-register/movements", payment, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var reschedule = new { startsAt = "2026-10-05T14:00:00+01:00", durationMinutes = 45 };
        using var stale = await Send(
            client,
            $"/api/appointments/{appointment}/{action}",
            action == "reschedule" ? reschedule : null,
            version: "\"1\""
        );
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        var detail = await client.GetFromJsonAsync<JsonElement>(
            $"/api/appointments/{appointment}?enrichXd=false"
        );
        Assert.Equal(2, detail.GetProperty("appointment").GetProperty("version").GetInt32());
        Assert.Equal("Scheduled", detail.GetProperty("appointment").GetProperty("status").GetString());
        Assert.Equal(35, detail.GetProperty("payment").GetProperty("amount").GetDecimal());
    }
}
