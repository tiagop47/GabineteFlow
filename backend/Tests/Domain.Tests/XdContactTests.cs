using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Tests;

public sealed class XdContactRulesTests
{
    [Theory]
    [InlineData("912000001", null, null, null, "912000001")]
    [InlineData(null, "912000002", "212000000", null, "912000002")] // landline in Phone1, mobile in MobilePhone2
    [InlineData("212000000", "912000003", null, null, "912000003")] // landline typed in a mobile field
    [InlineData(null, null, "212000000", "962000004", "962000004")]
    [InlineData(null, null, "912000005", "962000004", "912000005")]
    [InlineData(null, null, "212000000", "229000000", null)] // only landlines: no SMS
    [InlineData("", "  ", "", null, null)]
    [InlineData("+44 7700 900123", null, null, null, "+44 7700 900123")]
    [InlineData("912000001 / 962000002", null, null, null, null)] // two numbers in one field are not usable
    public void First_mobile_follows_the_decided_order_and_skips_landlines(
        string? mobile1,
        string? mobile2,
        string? phone1,
        string? phone2,
        string? expected
    )
    {
        Assert.Equal(expected, XdContactRules.FirstMobile(mobile1, mobile2, phone1, phone2));
    }

    [Fact]
    public void A_foreign_number_in_a_general_phone_field_is_not_taken_for_a_mobile()
    {
        Assert.Null(XdContactRules.FirstMobile(null, null, "+44 20 7946 0000", null));
    }

    [Theory]
    [InlineData("a@x.pt", "b@x.pt", "a@x.pt")]
    [InlineData(null, "b@x.pt", "b@x.pt")]
    [InlineData("", "b@x.pt", "b@x.pt")]
    [InlineData("não é email", "b@x.pt", "b@x.pt")]
    [InlineData("sem-dominio@local", null, null)]
    public void Contact_email_comes_before_the_general_one(string? contact, string? general, string? expected)
    {
        Assert.Equal(expected, XdContactRules.FirstEmail(contact, general));
    }

    [Theory]
    [InlineData("912000001", "+351 912 000 001", true)]
    [InlineData("912000001", "00351912000001", true)]
    [InlineData("912 000 001", "912-000-001", true)]
    [InlineData("912000001", "912000002", false)]
    [InlineData("912000001", null, false)]
    [InlineData(null, "  ", true)]
    public void The_same_phone_in_another_format_is_not_a_change(string? left, string? right, bool same)
    {
        Assert.Equal(same, XdContactRules.Same(XdContactField.Phone, left, right));
    }

    [Fact]
    public void An_email_differing_only_in_case_is_not_a_change()
    {
        Assert.True(XdContactRules.Same(XdContactField.Email, "A@x.pt", "a@X.PT"));
    }

    [Theory]
    [InlineData("912000001", true)]
    [InlineData("212000000", false)]
    [InlineData("+351 912 000 001 ramal", false)]
    [InlineData("+351 (912) - 000 - 001 --", false)] // longer than the XD column once kept as typed
    public void Only_a_mobile_that_fits_the_xd_column_can_be_written(string value, bool writable)
    {
        Assert.Equal(writable, XdContactRules.Writable(XdContactField.Phone, value));
    }

    [Theory]
    [InlineData(XdContactField.Email, null, true)]
    [InlineData(XdContactField.Email, " ", true)]
    [InlineData(XdContactField.Email, "ana@exemplo.pt", true)]
    [InlineData(XdContactField.Email, "ana@exemplo.pt; joao@exemplo.pt", false)] // two people in one field
    [InlineData(XdContactField.Email, "ver ficha em papel", false)]
    [InlineData(XdContactField.Phone, "912000001", true)]
    [InlineData(XdContactField.Phone, "212000000", false)] // landline
    public void Only_an_empty_field_or_a_single_contact_of_its_kind_is_overwritten_in_the_xd(
        XdContactField field,
        string? target,
        bool overwritable
    )
    {
        Assert.Equal(overwritable, XdContactRules.Overwritable(field, target));
    }
}

public sealed class XdContactStateTests
{
    private static readonly Guid Clinic = Guid.NewGuid();

    private static XdContactState Phone(string? synced = null)
    {
        var state = new XdContactState(Clinic, Guid.NewGuid(), XdContactField.Phone);
        if (synced is not null)
        {
            state.Reconcile(synced, synced, "s0", false);
        }

        return state;
    }

    private const string A = "912000001";
    private const string B = "912000002";
    private const string C = "912000003";

    [Fact]
    public void First_comparison_with_equal_values_only_records_the_baseline()
    {
        var state = Phone();
        Assert.Equal(XdContactAction.None, state.Reconcile("+351 " + A, A, "s", true));
        Assert.Equal(A, state.Synced);
    }

    [Fact]
    public void First_comparison_takes_the_xd_value_for_an_empty_record()
    {
        var state = Phone();
        Assert.Equal(XdContactAction.TakeFromXd, state.Reconcile(null, A, "s", true));
        Assert.Equal(A, state.Synced);
    }

    [Fact]
    public void First_comparison_with_two_different_values_asks_reception_instead_of_choosing()
    {
        var state = Phone();
        Assert.Equal(XdContactAction.None, state.Reconcile(A, B, "s", true));
        Assert.Equal(XdContactIssue.Conflict, state.Issue);
        Assert.Equal(B, state.IssueXdValue);
        Assert.Null(state.Synced);
    }

    [Fact]
    public void Only_the_xd_changed_the_xd_wins()
    {
        var state = Phone(A);
        Assert.Equal(XdContactAction.TakeFromXd, state.Reconcile(A, B, "s1", true));
        Assert.Equal(B, state.Synced);
    }

    [Theory]
    [InlineData(true, XdContactAction.WriteToXd)]
    [InlineData(false, XdContactAction.None)]
    public void Only_the_app_changed_goes_to_the_xd_when_writing_is_on(
        bool canWrite,
        XdContactAction expected
    )
    {
        Assert.Equal(expected, Phone(A).Reconcile(B, A, "s0", canWrite));
    }

    [Fact]
    public void Both_changed_is_never_decided_automatically()
    {
        var state = Phone(A);
        Assert.Equal(XdContactAction.None, state.Reconcile(B, C, "s1", true));
        Assert.Equal(XdContactIssue.Conflict, state.Issue);
    }

    [Fact]
    public void Both_changed_to_the_same_value_is_simply_synchronized()
    {
        var state = Phone(A);
        Assert.Equal(XdContactAction.None, state.Reconcile(B, B, "s1", true));
        Assert.Equal(B, state.Synced);
        Assert.Equal(XdContactIssue.None, state.Issue);
    }

    [Theory]
    [InlineData(null, A)] // emptied in the app
    [InlineData(A, null)] // emptied in the XD
    public void An_empty_side_never_erases_the_other(string? app, string? xd)
    {
        var state = Phone(A);
        Assert.Equal(XdContactAction.None, state.Reconcile(app, xd, "s1", true));
        Assert.Equal(A, state.Synced);
        Assert.Equal(XdContactIssue.None, state.Issue);
    }

    [Fact]
    public void A_landline_typed_in_the_app_is_not_written_to_the_mobile_field()
    {
        Assert.Equal(XdContactAction.None, Phone(A).Reconcile("212000000", A, "s0", true));
    }

    [Fact]
    public void A_confirmed_write_becomes_the_baseline()
    {
        var state = Phone(A);
        Assert.Equal(XdContactAction.WriteToXd, state.Reconcile(B, A, "s0", true));
        state.BeginWrite(A, B, "s0");
        state.WriteConfirmed("s1");
        Assert.Equal(XdContactAction.None, state.Reconcile(B, B, "s1", true));
        Assert.Equal(B, state.Synced);
        Assert.Null(state.WrittenValue);
    }

    [Fact]
    public void An_open_record_saved_in_the_xd_restores_the_old_value_and_is_reported_not_rewritten()
    {
        // Proved on the demonstration XD on 01/11/2026: the save brings the old number back, with a newer stamp.
        var state = Phone(A);
        state.BeginWrite(A, B, "s0");
        state.WriteConfirmed("s1");

        Assert.Equal(XdContactAction.None, state.Reconcile(B, A, "s2", true));

        Assert.Equal(XdContactIssue.WriteLost, state.Issue);
        Assert.Equal(A, state.IssueXdValue);
        Assert.Equal(A, state.Synced);
        // Later passes keep asking; nothing is written again and the old value is not accepted.
        Assert.Equal(XdContactAction.None, state.Reconcile(B, A, "s3", true));
        Assert.Equal(XdContactIssue.WriteLost, state.Issue);
    }

    [Fact]
    public void A_timeout_where_the_write_did_land_is_recognized_without_writing_again()
    {
        var state = Phone(A);
        state.BeginWrite(A, B, "s0");
        Assert.Equal(XdContactAction.None, state.Reconcile(B, B, "s1", true));
        Assert.Equal(B, state.Synced);
    }

    [Fact]
    public void A_timeout_where_nothing_changed_in_the_xd_may_try_again()
    {
        var state = Phone(A);
        state.BeginWrite(A, B, "s0");
        Assert.Equal(XdContactAction.WriteToXd, state.Reconcile(B, A, "s0", true));
    }

    [Fact]
    public void A_timeout_followed_by_a_save_in_the_xd_is_reported()
    {
        var state = Phone(A);
        state.BeginWrite(A, B, "s0");
        Assert.Equal(XdContactAction.None, state.Reconcile(B, A, "s5", true));
        Assert.Equal(XdContactIssue.WriteLost, state.Issue);
    }

    [Fact]
    public void A_third_value_appearing_during_a_write_is_a_conflict()
    {
        var state = Phone(A);
        state.BeginWrite(A, B, "s0");
        Assert.Equal(XdContactAction.None, state.Reconcile(B, C, "s1", true));
        Assert.Equal(XdContactIssue.Conflict, state.Issue);
        Assert.Equal(C, state.IssueXdValue);
    }

    [Fact]
    public void An_issue_follows_the_xd_value_and_ends_when_both_sides_agree()
    {
        var state = Phone(A);
        state.Reconcile(B, C, "s1", true);
        state.Reconcile(B, "912000009", "s2", true);
        Assert.Equal("912000009", state.IssueXdValue);
        state.Reconcile(B, B, "s3", true);
        Assert.Equal(XdContactIssue.None, state.Issue);
        Assert.Equal(B, state.Synced);
    }

    [Fact]
    public void Keeping_the_app_value_sends_it_on_the_next_pass_once()
    {
        var state = Phone(A);
        state.Reconcile(B, C, "s1", true);
        state.Resolve(false);
        Assert.Equal(C, state.Synced);
        Assert.Equal(XdContactAction.WriteToXd, state.Reconcile(B, C, "s1", true));
    }

    [Fact]
    public void Choosing_the_xd_value_needs_one_to_exist()
    {
        var state = Phone();
        state.BeginWrite(null, A, "s0");
        state.WriteConfirmed("s1");
        state.Reconcile(A, null, "s2", true);
        Assert.Equal(XdContactIssue.WriteLost, state.Issue);
        Assert.Throws<DomainException>(() => state.Resolve(true));
    }

    [Fact]
    public void Resolving_twice_is_a_conflict()
    {
        var state = Phone();
        state.Reconcile(A, B, "s", true);
        state.Resolve(true);
        Assert.Throws<ConflictException>(() => state.Resolve(true));
    }

    [Fact]
    public void An_anonymized_patient_never_receives_a_contact()
    {
        var patient = new Patient(Guid.NewGuid(), "Nome", DateTimeOffset.UtcNow);
        patient.Anonymize("Paciente anonimizado");
        Assert.Throws<DomainException>(() => patient.ApplyXdContact(XdContactField.Phone, A));
    }
}
