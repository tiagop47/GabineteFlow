using GabineteFlow.Application.Abstractions;
using GabineteFlow.Application.Dtos;
using GabineteFlow.Domain.Entities;
using GabineteFlow.Domain.Exceptions;

namespace GabineteFlow.Application.Services;

public sealed class PublicNewsService(IPublicNewsRepository repository, TimeProvider clock)
{
    public async Task<IReadOnlyList<PublicNewsView>> ListAsync(Guid clinic, CancellationToken ct)
    {
        return (await repository.ListAsync(clinic, ct)).Select(View).ToArray();
    }

    public async Task<PublicNewsView> CreateAsync(
        ClinicContext context,
        CreatePublicNews request,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow();
        var news = new PublicNews(context.ClinicId, request.Title, request.Body, now);
        await repository.AddAsync(news, context, now, ct);
        return View(news);
    }

    public async Task<PublicNewsView> UpdateAsync(
        ClinicContext context,
        Guid id,
        UpdatePublicNews request,
        CancellationToken ct
    )
    {
        var news = await repository.GetAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
        if (news.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        news.Update(request.Title, request.Body);
        await repository.SaveAsync(news, "OnlineBooking.NewsUpdated", context, clock.GetUtcNow(), ct);
        return View(news);
    }

    public async Task<PublicNewsView> PublishAsync(
        ClinicContext context,
        Guid id,
        ChangePublicNewsStatus request,
        CancellationToken ct
    )
    {
        var news = await repository.GetAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
        if (news.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        var now = clock.GetUtcNow();
        news.Publish(now);
        await repository.SaveAsync(news, "OnlineBooking.NewsPublished", context, now, ct);
        return View(news);
    }

    public async Task<PublicNewsView> WithdrawAsync(
        ClinicContext context,
        Guid id,
        ChangePublicNewsStatus request,
        CancellationToken ct
    )
    {
        var news = await repository.GetAsync(context.ClinicId, id, ct) ?? throw new NotFoundException();
        if (news.Version != request.Version)
        {
            throw new StaleVersionException();
        }

        news.Withdraw();
        await repository.SaveAsync(news, "OnlineBooking.NewsWithdrawn", context, clock.GetUtcNow(), ct);
        return View(news);
    }

    private static PublicNewsView View(PublicNews item)
    {
        return new PublicNewsView(
            item.Id,
            item.Title,
            item.Body,
            item.Status,
            item.PublishedAt,
            item.Version
        );
    }
}
