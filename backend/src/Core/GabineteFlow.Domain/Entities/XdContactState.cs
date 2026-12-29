using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

public enum XdContactIssue
{
    None,
    Conflict,
    WriteLost,
    NotWritable,
}

public enum XdContactAction
{
    None,
    TakeFromXd,
    WriteToXd,
}

/// <summary>
///     What the app knows about one contact field of one linked XD customer. Comparing both sides with the last
///     synchronized value tells which side changed. The XD records when a record was saved, never which field changed,
///     so when both sides changed nobody is chosen automatically: reception decides. An open record in the XD saves
///     everything back, restoring old values with a newer stamp, so a lost write is reported instead of being rewritten.
///     Deleted with its link, including on anonymization.
/// </summary>
public sealed class XdContactState : ClinicEntity
{
    private int? originalVersion;

    private XdContactState() { }

    public XdContactState(Guid clinicId, Guid referenceId, XdContactField field)
        : base(clinicId)
    {
        ReferenceId = Rules.Identifier(referenceId, "Ligação XD");
        Field = field;
    }

    public Guid ReferenceId { get; private set; }
    public ExternalCustomerReference Reference { get; private set; } = null!;
    public XdContactField Field { get; private set; }
    public string? Synced { get; private set; }
    public XdContactIssue Issue { get; private set; }
    public string? IssueXdValue { get; private set; }
    public int Version { get; private set; } = 1;
    public int ExpectedVersion => originalVersion ?? Version;

    // A write in progress: what the XD held and its stamp before writing, what was written and the stamp it got.
    public string? WrittenValue { get; private set; }
    public string? PreviousXdValue { get; private set; }
    public string? StampBefore { get; private set; }
    public string? WrittenStamp { get; private set; }

    public void AcceptVersion()
    {
        originalVersion = null;
    }

    public XdContactState Copy()
    {
        return (XdContactState)MemberwiseClone();
    }

    private void BumpVersion()
    {
        originalVersion ??= Version;
        Version++;
    }

    public XdContactAction Reconcile(string? appValue, string? xdValue, string? stamp, bool canWrite)
    {
        var before = Fingerprint();
        var action = ReconcileCore(appValue, xdValue, stamp, canWrite);
        if (Fingerprint() != before)
        {
            BumpVersion();
        }

        return action;
    }

    private XdContactAction ReconcileCore(string? appValue, string? xdValue, string? stamp, bool canWrite)
    {
        var app = XdContactRules.Clean(appValue);
        var xd = XdContactRules.Clean(xdValue);
        if (WrittenValue is not null && SettleWrite(xd, stamp))
        {
            return XdContactAction.None;
        }

        if (Issue != XdContactIssue.None)
        {
            if (xd is not null && Same(app, xd))
            {
                Synced = xd;
                ClearIssue();
            }
            else
            {
                IssueXdValue = xd;
            }

            return XdContactAction.None;
        }

        if (xd is not null && Same(app, xd))
        {
            Synced = xd;
            return XdContactAction.None;
        }

        if (Synced is null)
        {
            if (app is null)
            {
                return xd is null ? XdContactAction.None : Take(xd);
            }

            return xd is null ? Push(app, canWrite) : Flag(XdContactIssue.Conflict, xd);
        }

        // An empty side is not a change: it never erases the other one.
        var xdChanged = xd is not null && !Same(xd, Synced);
        var appChanged = app is not null && !Same(app, Synced);
        if (xdChanged && appChanged)
        {
            return Flag(XdContactIssue.Conflict, xd);
        }

        if (xdChanged)
        {
            return Take(xd!);
        }

        return appChanged ? Push(app!, canWrite) : XdContactAction.None;
    }

    /// <summary>Recorded before calling the XD, so that a timeout never leads to writing blindly again.</summary>
    public void BeginWrite(string? xdValue, string value, string? stamp)
    {
        PreviousXdValue = XdContactRules.Clean(xdValue);
        WrittenValue = value;
        StampBefore = stamp;
        WrittenStamp = null;
        BumpVersion();
    }

    public void WriteConfirmed(string? stamp)
    {
        WrittenStamp = stamp ?? "";
        BumpVersion();
    }

    public void WriteRefused()
    {
        ClearWrite();
        BumpVersion();
    }

    public void WriteNotPossible(string? xdValue)
    {
        ClearWrite();
        Flag(XdContactIssue.NotWritable, XdContactRules.Clean(xdValue));
        BumpVersion();
    }

    /// <summary>
    ///     Reception chose. With the XD value as the new baseline, keeping the app's value makes it a plain change
    ///     on the app's side, and it follows the normal path to the XD.
    /// </summary>
    public void Resolve(bool useXd)
    {
        if (Issue == XdContactIssue.None)
        {
            throw new ConflictException("Este contacto já não precisa de revisão.");
        }

        if (useXd && IssueXdValue is null)
        {
            throw new DomainException("O XD não tem valor para este contacto.");
        }

        Synced = IssueXdValue;
        ClearIssue();
        BumpVersion();
    }

    public string Fingerprint()
    {
        return string.Join(
            '|',
            Synced,
            Issue,
            IssueXdValue,
            WrittenValue,
            PreviousXdValue,
            StampBefore,
            WrittenStamp
        );
    }

    // Returns true when nothing else may happen in this pass.
    private bool SettleWrite(string? xd, string? stamp)
    {
        if (Same(xd, WrittenValue))
        {
            Synced = xd;
            ClearWrite();
            return false;
        }

        var backToPrevious = Same(xd, PreviousXdValue);
        // Back to the old value after our write, or a save in the XD while the outcome was unknown: lost.
        if (backToPrevious && (WrittenStamp is not null || stamp != StampBefore))
        {
            ClearWrite();
            Flag(XdContactIssue.WriteLost, xd);
            return true;
        }

        // Unchanged since before a write with an unknown outcome means it never landed; safe to evaluate again.
        ClearWrite();
        return false;
    }

    private XdContactAction Take(string xd)
    {
        Synced = xd;
        return XdContactAction.TakeFromXd;
    }

    private XdContactAction Push(string app, bool canWrite)
    {
        return canWrite && XdContactRules.Writable(Field, app)
            ? XdContactAction.WriteToXd
            : XdContactAction.None;
    }

    private XdContactAction Flag(XdContactIssue issue, string? xd)
    {
        Issue = issue;
        IssueXdValue = xd;
        return XdContactAction.None;
    }

    private void ClearIssue()
    {
        Issue = XdContactIssue.None;
        IssueXdValue = null;
    }

    private void ClearWrite()
    {
        WrittenValue = null;
        PreviousXdValue = null;
        StampBefore = null;
        WrittenStamp = null;
    }

    private bool Same(string? left, string? right)
    {
        return XdContactRules.Same(Field, left, right);
    }
}
