namespace GabineteFlow.Application.Dtos;

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount)
{
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(TotalCount / (double)PageSize));

    public PagedResult<TResult> Map<TResult>(Func<T, TResult> map)
    {
        return new PagedResult<TResult>(Items.Select(map).ToArray(), Page, PageSize, TotalCount);
    }
}
