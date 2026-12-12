using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Mappers;
using GabineteFlow.Domain;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;
using GabineteFlow.Scheduling.Services;

namespace GabineteFlow.Application.Services;

public sealed partial class ClinicApplication
{
    public async Task<PatientView> GetPatientAsync(Guid clinic, Guid id, CancellationToken ct)
    {
        var patient = await store.GetPatientAsync(clinic, id, ct) ?? throw new NotFoundException();
        var view = patient.ToDto();
        if (patient.IsAnonymized)
            return view;
        if (!await store.HasXdReferenceAsync(patient.OrganizationId, id, ct))
            return view;
        view = view with { BirthDate = null, BirthDateReadOnly = true, LocalBirthDate = patient.BirthDate };
        if (modules is null || !await modules.HasModuleAsync(patient.OrganizationId, "XdSync", ct))
            return view;
        var reference = await store.GetReferenceAsync(clinic, id, ct);
        if (reference is null || !xd.Capabilities.CustomerRead || reference.ConnectionId != xd.ConnectionId)
            return view;
        try
        {
            var dates = await xd.GetCustomerBirthdaysAsync([reference.CustomerKey], ct);
            var matches = dates
                .Where(x =>
                    string.Equals(x.CustomerKey, reference.CustomerKey, StringComparison.OrdinalIgnoreCase)
                )
                .ToArray();
            return view with
            {
                BirthDate =
                    matches.Length == 1 && matches[0].CustomerId == reference.CustomerId
                        ? matches[0].BirthDate
                        : null,
            };
        }
        catch (Exception ex) when (ex is XdUnavailableException or XdNotConfiguredException)
        {
            return view;
        }
    }
}
