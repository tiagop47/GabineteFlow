using GabineteFlow.Application.Services;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Tests.Unitarios;

public sealed class OnlineBookingValidationTests
{
    [Theory]
    [InlineData("912 345 678", "912345678")]
    [InlineData("+351 912 345 678", "+351912345678")]
    [InlineData("+33 6 12 34 56 78", "+33612345678")]
    public void Valid_phone_representation_stays_stable_for_request_replay(string input, string expected)
    {
        Assert.Equal(expected, OnlineBookingService.NormalizePhone(input));
    }

    [Theory]
    [InlineData("٩١٢٣٤٥٦٧٨")]
    [InlineData("+٣٥١٩١٢٣٤٥٦٧٨")]
    [InlineData("+000000000")]
    [InlineData("not-a-number")]
    public void Unusable_phone_forms_cannot_bypass_the_pending_contact_limit(string input)
    {
        Assert.Throws<DomainException>(() => OnlineBookingService.NormalizePhone(input));
    }
}
