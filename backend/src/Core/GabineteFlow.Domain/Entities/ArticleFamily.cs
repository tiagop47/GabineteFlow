using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Domain.Entities;

/// <summary>A button group on the sale screen. Families nest, and an imported one belongs to the XD.</summary>
public sealed class ArticleFamily : ClinicEntity
{
    public const int MaxNameLength = 60;
    public const int MaxDepth = 5;

    private ArticleFamily() { }

    public ArticleFamily(Guid clinicId, string name, int sortOrder = 0)
        : base(clinicId)
    {
        Name = Rules.Text(name, MaxNameLength, "Família");
        SortOrder = sortOrder;
    }

    public int Version { get; private set; } = 1;
    public string Name { get; private set; } = "";
    public Guid? ParentId { get; private set; }
    public int SortOrder { get; private set; }
    public bool Active { get; private set; } = true;
    public int? XdGroupId { get; private set; }

    public static ArticleFamily FromXd(Guid clinicId, int xdGroupId, string name, int sortOrder = 0)
    {
        return new ArticleFamily(clinicId, name, sortOrder) { XdGroupId = xdGroupId };
    }

    public void Update(string name, int sortOrder)
    {
        RefuseIfImported();
        Name = Rules.Text(name, MaxNameLength, "Família");
        SortOrder = sortOrder;
        Version++;
    }

    public void SyncFromXd(string name, bool active, int sortOrder = 0)
    {
        var syncedName = Rules.Text(name, MaxNameLength, "Família");
        if (syncedName == Name && active == Active && sortOrder == SortOrder)
        {
            return;
        }

        Name = syncedName;
        Active = active;
        SortOrder = sortOrder;
        Version++;
    }

    /// <param name="parentsById">Every family of this clinic, with its current parent.</param>
    public void MoveTo(Guid? parentId, IReadOnlyDictionary<Guid, Guid?> parentsById)
    {
        var depth = 1;
        for (var current = parentId; current is not null; depth++)
        {
            if (current == Id)
            {
                throw new DomainException("Uma família não pode ficar dentro de si própria.");
            }

            if (depth >= MaxDepth)
            {
                throw new DomainException($"As famílias só podem ter até {MaxDepth} níveis.");
            }

            if (!parentsById.TryGetValue(current.Value, out current))
            {
                throw new NotFoundException();
            }
        }

        // Moving a family carries its subfamilies with it.
        if (depth + LevelsBelow(Id, parentsById) > MaxDepth)
        {
            throw new DomainException($"As famílias só podem ter até {MaxDepth} níveis.");
        }

        if (ParentId == parentId)
        {
            return;
        }

        ParentId = parentId;
        Version++;
    }

    private static int LevelsBelow(Guid family, IReadOnlyDictionary<Guid, Guid?> parentsById)
    {
        var children = parentsById.Where(x => x.Value == family).Select(x => x.Key).ToList();
        return children.Count == 0 ? 0 : 1 + children.Max(child => LevelsBelow(child, parentsById));
    }

    public void Deactivate()
    {
        RefuseIfImported();
        if (!Active)
        {
            return;
        }

        Active = false;
        Version++;
    }

    private void RefuseIfImported()
    {
        if (XdGroupId is not null)
        {
            throw new ConflictException("Esta família vem do XD: altere-a no XD.");
        }
    }
}
