using GabineteFlow.Application.Dtos;

namespace GabineteFlow.Application.Signing;

/// <summary>
///     Application-level authorization rules and default RGPD template content for tablet document signing.
/// </summary>
public static class SigningPolicy
{
    public const string DefaultRgpdTitle = "Proteção de dados e comunicações promocionais";

    public const string DefaultRgpdBody =
        "Os seus dados pessoais são tratados por este gabinete para prestar os serviços que solicita, gerir as "
        + "marcações e cumprir obrigações legais. Pode pedir o acesso, a retificação, a portabilidade ou o "
        + "apagamento dos seus dados e apresentar reclamação à CNPD.\n\n"
        + "As opções abaixo são facultativas e independentes. Pode recusar ou retirar o consentimento a qualquer "
        + "momento, sem afetar os serviços prestados.";

    public static readonly IReadOnlyList<DocumentTemplateOption> DefaultRgpdOptions =
    [
        new(SigningDocumentRenderer.PromotionalSms, "Aceito receber comunicações promocionais por SMS."),
        new(SigningDocumentRenderer.PromotionalEmail, "Aceito receber comunicações promocionais por email."),
    ];

    public static void RequireLeader(EstablishmentExecutionContext tenant)
    {
        if (tenant.OrganizationRole != "Leader")
        {
            throw new UnauthorizedAccessException(
                "Só o líder pode consultar ou alterar documentos assinados."
            );
        }
    }

    public static void RequireIssuer(EstablishmentExecutionContext tenant)
    {
        if (tenant.UserRole is not ("Admin" or "Reception") && tenant.OrganizationRole != "Leader")
        {
            throw new UnauthorizedAccessException("Sem permissão para recolher assinaturas.");
        }
    }

    public static bool CanUsePin(EstablishmentExecutionContext context)
    {
        return context.UserRole is "Admin" or "Reception" || context.OrganizationRole == "Leader";
    }

    public static void RequirePinManager(EstablishmentExecutionContext tenant, string memberUserId)
    {
        if (tenant.OrganizationRole != "Leader" && memberUserId != tenant.UserId)
        {
            throw new UnauthorizedAccessException("Só o líder pode definir o PIN de outro colaborador.");
        }
    }
}
