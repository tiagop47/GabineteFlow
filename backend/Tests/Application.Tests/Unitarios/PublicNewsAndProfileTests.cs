using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Enums;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class PublicNewsAndProfileTests
{
    [Fact]
    public void PublicProfile_page_published_defaults_to_null_and_omission_preserves_existing_value()
    {
        var profile = new PublicProfile(Guid.NewGuid());
        Assert.Null(profile.PagePublished);

        profile.Update(null, null, null, null, null, null, null, null, [], true, true, false, true);
        Assert.Null(profile.PagePublished);

        profile.Update(
            "Frase",
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            [],
            true,
            true,
            false,
            true,
            pagePublished: true
        );
        Assert.True(profile.PagePublished);

        // Omitting pagePublished (null) preserves the previously persisted boolean.
        profile.Update("Outra frase", null, null, null, null, null, null, null, [], true, true, false, true);
        Assert.True(profile.PagePublished);

        profile.Update(
            "Oculta",
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            [],
            true,
            true,
            false,
            true,
            pagePublished: false
        );
        Assert.False(profile.PagePublished);

        profile.Update("Ainda oculta", null, null, null, null, null, null, null, [], true, true, false, true);
        Assert.False(profile.PagePublished);
    }

    [Fact]
    public void PublicNews_validates_title_body_trimming_lengths_and_control_characters()
    {
        var clinicId = Guid.NewGuid();
        var createdAt = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.FromHours(1));

        var item = new PublicNews(clinicId, "  Horário de Natal  ", "  Linha 1\nLinha 2  ", createdAt);
        Assert.Equal("Horário de Natal", item.Title);
        Assert.Equal("Linha 1\nLinha 2", item.Body);
        Assert.Equal(PublicNewsStatus.Draft, item.Status);
        Assert.Null(item.PublishedAt);
        Assert.Equal(createdAt.ToUniversalTime(), item.CreatedAt);
        Assert.Equal(1, item.Version);

        Assert.Throws<DomainException>(() => new PublicNews(clinicId, "   ", "Texto", createdAt));
        Assert.Throws<DomainException>(() => new PublicNews(clinicId, "Título", "   ", createdAt));
        Assert.Throws<DomainException>(() =>
            new PublicNews(clinicId, new string('a', PublicNews.TitleMaxLength + 1), "Texto", createdAt)
        );
        Assert.Throws<DomainException>(() =>
            new PublicNews(clinicId, "Título", new string('b', PublicNews.BodyMaxLength + 1), createdAt)
        );
        Assert.Throws<DomainException>(() =>
            new PublicNews(clinicId, "Linha 1\nLinha 2", "Texto", createdAt)
        );
        Assert.Throws<DomainException>(() =>
            new PublicNews(clinicId, "Título", "Texto\0invalido", createdAt)
        );
    }

    [Fact]
    public void PublicNews_enforces_lifecycle_transitions_and_records_utc_publish_timestamp()
    {
        var clinicId = Guid.NewGuid();
        var t0 = new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero);
        var t1 = new DateTimeOffset(2026, 11, 20, 12, 30, 0, TimeSpan.FromHours(2));
        var t2 = new DateTimeOffset(2026, 11, 21, 8, 15, 0, TimeSpan.Zero);

        var item = new PublicNews(clinicId, "Rascunho", "Corpo inicial", t0);

        // Draft cannot be withdrawn.
        Assert.Throws<ConflictException>(() => item.Withdraw());
        Assert.Equal(1, item.Version);

        // Draft can be edited.
        item.Update("Rascunho revisto", "Corpo revisto");
        Assert.Equal(2, item.Version);
        Assert.Equal(PublicNewsStatus.Draft, item.Status);

        // Draft -> Published converts timestamp to UTC.
        item.Publish(t1);
        Assert.Equal(PublicNewsStatus.Published, item.Status);
        Assert.Equal(t1.ToUniversalTime(), item.PublishedAt);
        Assert.Equal(TimeSpan.Zero, item.PublishedAt!.Value.Offset);
        Assert.Equal(3, item.Version);

        // Published cannot be edited or published again.
        Assert.Throws<ConflictException>(() => item.Update("Alterado", "Novo"));
        Assert.Throws<ConflictException>(() => item.Publish(t2));
        Assert.Equal(3, item.Version);

        // Published -> Withdrawn.
        item.Withdraw();
        Assert.Equal(PublicNewsStatus.Withdrawn, item.Status);
        Assert.Equal(4, item.Version);

        // Withdrawn cannot be withdrawn again.
        Assert.Throws<ConflictException>(() => item.Withdraw());

        // Withdrawn is unpublished, so it can be edited and republished.
        item.Update("Nova edição", "Texto atualizado");
        Assert.Equal(5, item.Version);
        item.Publish(t2);
        Assert.Equal(PublicNewsStatus.Published, item.Status);
        Assert.Equal(t2, item.PublishedAt);
        Assert.Equal(6, item.Version);
    }
}
