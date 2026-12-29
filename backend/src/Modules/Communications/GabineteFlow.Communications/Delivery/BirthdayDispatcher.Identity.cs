namespace GabineteFlow.Communications;

internal sealed partial class BirthdayDispatcher
{
    private static (DateOnly? BirthDate, BirthdayLink? Link, string? SkipReason) ResolvePatientBirthDate(
        ClinicPlanContext clinicContext,
        BirthdayPageContext pageContext,
        BirthdayRecipient patient
    )
    {
        if (pageContext.LinkedPatientIds.Contains(patient.Id))
        {
            var link = pageContext.ClinicLinks.FirstOrDefault(x =>
                x.PatientId == patient.Id && x.ConnectionId == pageContext.XdSnapshot?.ConnectionId
            );
            if (
                link is null
                || pageContext.XdSnapshot is null
                || pageContext.XdSnapshot.ConnectionId == Guid.Empty
            )
            {
                return (null, null, "Ligação ou data XD indisponível neste gabinete");
            }

            var matches = pageContext
                .XdSnapshot.Customers.Where(x =>
                    string.Equals(x.CustomerKey, link.CustomerKey, StringComparison.OrdinalIgnoreCase)
                )
                .ToArray();
            if (matches.Length != 1 || matches[0].CustomerId != link.CustomerId)
            {
                return (null, link, "Identidade XD ausente ou ambígua");
            }

            return (matches[0].BirthDate, link, null);
        }

        if (
            pageContext.LastVisits.TryGetValue(patient.Id, out var lastClinic)
            && lastClinic != clinicContext.ClinicId
            && pageContext.SendingClinics.Contains(lastClinic)
        )
        {
            return (null, null, "A cargo de outro gabinete");
        }

        return (patient.BirthDate, null, null);
    }
}
