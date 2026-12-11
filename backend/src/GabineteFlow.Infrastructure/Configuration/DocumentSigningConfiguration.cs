using GabineteFlow.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace GabineteFlow.Infrastructure.Configuration;

public sealed class DocumentTemplateVersionConfiguration : IEntityTypeConfiguration<DocumentTemplateVersion>
{
    public void Configure(EntityTypeBuilder<DocumentTemplateVersion> builder)
    {
        builder.ToTable("DocumentTemplateVersions");
        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.OrganizationId, x.Id });
        builder.Property(x => x.TemplateKey).HasMaxLength(80);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Title).HasMaxLength(160);
        builder.Property(x => x.OptionsJson).HasColumnType("jsonb");
        builder.Property(x => x.PublishedByUserId).HasMaxLength(450);
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.TemplateKey,
                x.Revision,
            })
            .IsUnique();
        // One published revision per template and organization.
        builder
            .HasIndex(x => new { x.OrganizationId, x.TemplateKey })
            .IsUnique()
            .HasFilter("\"Status\" = 'Published'")
            .HasDatabaseName("IX_DocumentTemplateVersions_Published");
    }
}

public sealed class SigningRequestConfiguration : IEntityTypeConfiguration<SigningRequest>
{
    public void Configure(EntityTypeBuilder<SigningRequest> builder)
    {
        builder.ToTable("SigningRequests");
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.StatusReason).HasMaxLength(40);
        builder.Property(x => x.CreatedByUserId).HasMaxLength(450);
        builder.Property(x => x.WitnessUserId).HasMaxLength(450);
        builder.Property(x => x.ClosedByUserId).HasMaxLength(450);
        builder.Property(x => x.AccessSecretHash).HasMaxLength(64).IsFixedLength();
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.HasIndex(x => x.AccessSecretHash).IsUnique();
        builder.HasIndex(x => new
        {
            x.ClinicId,
            x.PatientId,
            x.CreatedAtUtc,
        });
        builder.HasIndex(x => new
        {
            x.ClinicId,
            x.Status,
            x.ExpiresAtUtc,
        });
        // At most one open request per patient and document kind in the organization.
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.PatientId,
                x.Kind,
            })
            .IsUnique()
            .HasFilter("\"Status\" = 'Pending'")
            .HasDatabaseName("IX_SigningRequests_Pending");
        builder
            .HasOne<Patient>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.PatientId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<DocumentTemplateVersion>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.TemplateVersionId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<StaffMember>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.WitnessStaffMemberId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class SignedDocumentConfiguration : IEntityTypeConfiguration<SignedDocument>
{
    public void Configure(EntityTypeBuilder<SignedDocument> builder)
    {
        builder.ToTable("SignedDocuments");
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.TemplateKey).HasMaxLength(80);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.DocumentTitle).HasMaxLength(160);
        builder.Property(x => x.DocumentSha256).HasMaxLength(64).IsFixedLength();
        builder.Property(x => x.SubmissionSha256).HasMaxLength(64).IsFixedLength();
        builder.Property(x => x.OptionsJson).HasColumnType("jsonb");
        builder.Property(x => x.StrokesJson).HasColumnType("jsonb");
        builder.Property(x => x.SignerName).HasMaxLength(100);
        builder.Property(x => x.WitnessUserId).HasMaxLength(450);
        builder.HasIndex(x => x.SigningRequestId).IsUnique();
        builder
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.PatientId,
                x.ProofSequence,
            })
            .IsUnique();
        builder.HasIndex(x => new
        {
            x.OrganizationId,
            x.PatientId,
            x.SignedAtUtc,
        });
        builder
            .HasOne<SigningRequest>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.SigningRequestId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<Patient>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.PatientId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder
            .HasOne<DocumentTemplateVersion>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.TemplateVersionId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class DocumentRevocationConfiguration : IEntityTypeConfiguration<DocumentRevocation>
{
    public void Configure(EntityTypeBuilder<DocumentRevocation> builder)
    {
        builder.ToTable("DocumentRevocations");
        ClinicEntityConfiguration.Configure(builder);
        builder.Property(x => x.Scope).HasConversion<string>().HasMaxLength(40);
        builder.Property(x => x.RevokedByUserId).HasMaxLength(450);
        builder.HasIndex(x => new { x.SignedDocumentId, x.Scope }).IsUnique();
        builder.HasIndex(x => new
        {
            x.OrganizationId,
            x.PatientId,
            x.RevokedAtUtc,
        });
        builder
            .HasOne<SignedDocument>()
            .WithMany()
            .HasForeignKey(x => new { x.ClinicId, x.SignedDocumentId })
            .HasPrincipalKey(x => new { x.ClinicId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class StaffPinCredentialConfiguration : IEntityTypeConfiguration<StaffPinCredential>
{
    public void Configure(EntityTypeBuilder<StaffPinCredential> builder)
    {
        builder.ToTable("StaffPinCredentials");
        builder.HasKey(x => x.StaffMemberId);
        builder.Property(x => x.PinHash).HasMaxLength(450);
        builder.Property(x => x.UpdatedByUserId).HasMaxLength(450);
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder
            .HasOne<StaffMember>()
            .WithMany()
            .HasForeignKey(x => new { x.OrganizationId, x.StaffMemberId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
