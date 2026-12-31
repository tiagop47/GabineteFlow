using GabineteFlow.Application.Dtos;
using GabineteFlow.Application.Signing;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class SigningDocumentTests
{
    private static readonly DocumentTemplateOption[] Options =
    [
        new(SigningDocumentRenderer.PromotionalSms, "SMS promocional"),
        new(SigningDocumentRenderer.PromotionalEmail, "Email promocional"),
    ];

    private static readonly int[][] TwoPointStroke =
    [
        [1, 1],
        [2, 2],
    ];

    private static string Render(SigningChoices choices)
    {
        return SigningDocumentRenderer.Render(
            "Gabinete Teste",
            "Cliente Ficticio",
            "Titulo",
            2,
            "Corpo\r\ndo texto",
            Options,
            choices
        );
    }

    [Fact]
    public void Rendering_is_deterministic_and_each_choice_changes_the_hash()
    {
        var none = Render(new SigningChoices(false, false));
        Assert.Equal(none, Render(new SigningChoices(false, false)));
        Assert.Contains("[ ] SMS promocional", none);
        Assert.DoesNotContain('\r', none);
        var sms = Render(new SigningChoices(true, false));
        var email = Render(new SigningChoices(false, true));
        Assert.Contains("[x] SMS promocional", sms);
        var hashes = new[] { none, sms, email, Render(new SigningChoices(true, true)) }
            .Select(SigningDocumentRenderer.Sha256)
            .ToHashSet();
        Assert.Equal(4, hashes.Count);
        Assert.All(hashes, x => Assert.Matches("^[0-9a-f]{64}$", x));
    }

    [Fact]
    public void Choices_must_be_explicit_for_every_channel()
    {
        Assert.Throws<DomainException>(() => SigningDocumentRenderer.RequireChoices(null));
        Assert.Throws<DomainException>(() =>
            SigningDocumentRenderer.RequireChoices(new SigningChoices(true, null))
        );
        Assert.NotNull(SigningDocumentRenderer.RequireChoices(new SigningChoices(false, false)));
    }

    [Fact]
    public void Template_options_are_exactly_the_two_promotional_channels()
    {
        Assert.Equal(2, SigningDocumentRenderer.ValidateRgpdMarketingOptions(Options).Count);
        Assert.Throws<DomainException>(() =>
            SigningDocumentRenderer.ValidateRgpdMarketingOptions([Options[0]])
        );
        Assert.Throws<DomainException>(() =>
            SigningDocumentRenderer.ValidateRgpdMarketingOptions([Options[0], Options[0]])
        );
        Assert.Throws<DomainException>(() =>
            SigningDocumentRenderer.ValidateRgpdMarketingOptions([
                Options[0],
                new DocumentTemplateOption("servico", "Assistência"),
            ])
        );
    }

    [Fact]
    public void Strokes_accept_the_limits_and_refuse_anything_beyond()
    {
        Assert.Equal(
            (1, 2),
            SignatureStrokes.Validate([
                [
                    [0, 0],
                    [4096, 4096],
                ],
            ])
        );
        var full = Enumerable
            .Range(0, 6)
            .Select(_ => Enumerable.Range(0, 200).Select(i => new[] { i, i }).ToArray())
            .ToArray();
        Assert.Equal((6, 1200), SignatureStrokes.Validate(full));

        int[][][][] invalid =
        [
            [],
            [
                [
                    [1, 1],
                ],
            ],
            [
                [
                    [-1, 0],
                    [1, 1],
                ],
            ],
            [
                [
                    [0, 4097],
                    [1, 1],
                ],
            ],
            [
                [
                    [0, 0, 0],
                    [1, 1],
                ],
            ],
            [
                [
                    [0],
                    [1, 1],
                ],
            ],
            [
                [],
            ],
            Enumerable.Range(0, 7).Select(_ => TwoPointStroke).ToArray(),
            [Enumerable.Range(0, 251).Select(i => new[] { i, i }).ToArray()],
            Enumerable
                .Range(0, 6)
                .Select(_ => Enumerable.Range(0, 201).Select(i => new[] { i, i }).ToArray())
                .ToArray(),
        ];
        foreach (var strokes in invalid)
        {
            Assert.Throws<DomainException>(() => SignatureStrokes.Validate(strokes));
        }

        Assert.Throws<DomainException>(() => SignatureStrokes.Validate(null));
    }

    [Fact]
    public void Signer_name_is_required_free_text_without_control_characters()
    {
        Assert.Equal("Maria Ficticia", SigningDocumentRenderer.SignerName("  Maria Ficticia "));
        Assert.Throws<DomainException>(() => SigningDocumentRenderer.SignerName(" "));
        Assert.Throws<DomainException>(() => SigningDocumentRenderer.SignerName("A"));
        Assert.Throws<DomainException>(() => SigningDocumentRenderer.SignerName("Nome\u0000"));
        Assert.Throws<DomainException>(() => SigningDocumentRenderer.SignerName(new string('a', 101)));
    }

    [Fact]
    public void Submission_hash_separates_identical_from_different_submissions()
    {
        int[][][] strokes =
        [
            [
                [1, 1],
                [2, 2],
            ],
        ];
        var hash = new string('a', 64);
        var first = SigningDocumentRenderer.SubmissionSha256(
            hash,
            new SigningChoices(true, false),
            "Nome",
            strokes
        );
        Assert.Equal(
            first,
            SigningDocumentRenderer.SubmissionSha256(
                hash,
                new SigningChoices(true, false),
                "Nome",
                [
                    [
                        [1, 1],
                        [2, 2],
                    ],
                ]
            )
        );
        Assert.NotEqual(
            first,
            SigningDocumentRenderer.SubmissionSha256(
                hash,
                new SigningChoices(true, false),
                "Nome",
                [
                    [
                        [1, 1],
                        [2, 3],
                    ],
                ]
            )
        );
        Assert.NotEqual(
            first,
            SigningDocumentRenderer.SubmissionSha256(hash, new SigningChoices(false, false), "Nome", strokes)
        );
    }

    [Fact]
    public void Unlock_failures_lock_the_request_for_fifteen_minutes()
    {
        var now = DateTimeOffset.Parse("2026-11-25T10:00:00Z");
        var request = new SigningRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            DocumentKind.RgpdMarketingConsent,
            new string('a', 64),
            now,
            now.AddMinutes(30),
            "user",
            Guid.NewGuid(),
            Guid.NewGuid(),
            "witness"
        );
        for (var i = 0; i < 4; i++)
        {
            request.RegisterUnlockFailure(now);
        }

        Assert.False(request.IsUnlockLocked(now));
        request.RegisterUnlockFailure(now);
        Assert.True(request.IsUnlockLocked(now.AddMinutes(14)));
        Assert.False(request.IsUnlockLocked(now.AddMinutes(15)));
        Assert.True(StaffPinCredential.IsValidFormat("1234"));
        Assert.False(StaffPinCredential.IsValidFormat("123"));
        Assert.False(StaffPinCredential.IsValidFormat("123456789"));
        Assert.False(StaffPinCredential.IsValidFormat("12a4"));
    }
}
