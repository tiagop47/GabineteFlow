using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GabineteFlow.Invoicing;

public interface IInvoicingDatabase
{
    DbContext Context { get; }
}

/// <summary>Host port: whether an organization has a given commercial module licensed (Invoicing, XdSync).</summary>
public interface IInvoicingLicensing
{
    Task<bool> HasModuleAsync(Guid organizationId, string moduleCode, CancellationToken ct);
}

public static class InvoicingModule
{
    public static IServiceCollection AddInvoicing(this IServiceCollection services)
    {
        services.TryAddSingleton<InvoicingWakeup>();
        services.AddScoped<FiscalPlanner>();
        services.AddScoped<IFiscalPlanner>(sp => sp.GetRequiredService<FiscalPlanner>());
        services.AddScoped<FiscalProcessor>();
        services.AddHostedService<InvoicingWorker>();
        return services;
    }

    public static void ApplyInvoicing(this ModelBuilder model)
    {
        var documents = model.Entity<FiscalDocument>();
        documents.ToTable("documents", "invoicing");
        documents
            .HasIndex(x => new
            {
                x.OrganizationId,
                x.SourceType,
                x.SourceId,
                x.Action,
                x.Revision,
            })
            .IsUnique();
        documents.HasIndex(x => new { x.OrganizationId, x.NextRunAt });
        documents.HasIndex(x => new { x.OrganizationId, x.NextOrphanCheckAt });
        documents
            .HasOne<FiscalDocument>()
            .WithMany()
            .HasForeignKey(x => x.RelatedDocumentId)
            .OnDelete(DeleteBehavior.Restrict);
        documents.Property(x => x.Version).IsConcurrencyToken();
        documents.Property(x => x.PayloadJson).HasColumnType("jsonb");
        documents.Property(x => x.PayloadHash).HasMaxLength(64);
        documents.Property(x => x.Total).HasPrecision(12, 2);
        documents.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
        documents.Property(x => x.SourceType).HasConversion<string>().HasMaxLength(20);
        documents.Property(x => x.Action).HasConversion<string>().HasMaxLength(20);
        documents.Property(x => x.DocumentType).HasConversion<string>().HasMaxLength(20);

        var lines = model.Entity<FiscalDocumentLine>();
        lines.ToTable("document_lines", "invoicing");
        lines.HasKey(x => new { x.FiscalDocumentId, x.Position });
        lines
            .HasOne<FiscalDocument>()
            .WithMany()
            .HasForeignKey(x => x.FiscalDocumentId)
            .OnDelete(DeleteBehavior.Restrict);
        lines.Property(x => x.Quantity).HasPrecision(12, 4);
        lines.Property(x => x.NetPrice).HasPrecision(14, 6);
        lines.Property(x => x.TaxRate).HasPrecision(6, 3);
        lines.Property(x => x.Total).HasPrecision(12, 2);

        var attempts = model.Entity<FiscalDocumentAttempt>();
        attempts.ToTable("document_attempts", "invoicing");
        attempts.HasKey(x => new { x.FiscalDocumentId, x.AttemptNumber });
        attempts.HasIndex(x => x.Reference).IsUnique();
        attempts
            .HasOne<FiscalDocument>()
            .WithMany()
            .HasForeignKey(x => x.FiscalDocumentId)
            .OnDelete(DeleteBehavior.Restrict);
        attempts.Property(x => x.Reference).HasMaxLength(50);
        attempts.Property(x => x.Result).HasConversion<string>().HasMaxLength(24);

        var events = model.Entity<FiscalDocumentEvent>();
        events.ToTable("document_events", "invoicing");
        events
            .HasOne<FiscalDocument>()
            .WithMany()
            .HasForeignKey(x => x.FiscalDocumentId)
            .OnDelete(DeleteBehavior.Restrict);
        events.Property(x => x.PreviousState).HasConversion<string>().HasMaxLength(20);
        events.Property(x => x.State).HasConversion<string>().HasMaxLength(20);

        var settings = model.Entity<InvoicingSettings>();
        settings.ToTable("settings", "invoicing");
        settings.HasKey(x => x.OrganizationId);
    }
}

public sealed class InvoicingWakeup
{
    private readonly Channel<bool> channel = Channel.CreateBounded<bool>(1);

    public void Signal()
    {
        channel.Writer.TryWrite(true);
    }

    internal async Task WaitAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            await channel.Reader.ReadAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }
}
