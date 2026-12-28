namespace GabineteFlow.Admin.Domain.Enums;

public enum SubscriptionStatus
{
    Trial = 1,
    Active = 2,
    PastDue = 3,
    Suspended = 4,
    Cancelled = 5,
}

public enum OrganizationStatus
{
    Active = 1,
    Suspended = 2,
    Archived = 3,
}

public enum EstablishmentRole
{
    Admin = 1,
    Reception = 2,
    Practitioner = 3,
}

public enum ModuleScope
{
    Organization = 1,
    Establishment = 2,
}

public enum IntegrationProvider
{
    Xd = 1,
    USendit = 2,

    // Historical rows only: email moved from Mailgun to Resend; kept so stored "Mailgun" values still load.
    Mailgun = 3,
    Resend = 4,
    Custom = 5,
}
