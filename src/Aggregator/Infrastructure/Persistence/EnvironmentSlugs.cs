using ContainerForest.Aggregator.Domain.Environments;
using Microsoft.EntityFrameworkCore;

namespace ContainerForest.Aggregator.Infrastructure.Persistence;

/// <summary>
/// Gives environments created before slugs existed one made from their name (<see cref="DockerEnvironment.SlugFrom"/>),
/// after the migration that adds the column. Runs at every start and does nothing once every environment has a slug.
/// </summary>
internal static class EnvironmentSlugs
{
    public static async Task FillMissingAsync(AggregatorDbContext db, CancellationToken cancellationToken)
    {
        var all = await db.Environments
            .AsNoTracking()
            .OrderBy(e => e.CreatedAt)
            .Select(e => new { e.Id, e.Name, Slug = (string?)e.Slug })
            .ToListAsync(cancellationToken);
        if (all.All(e => e.Slug is not null))
        {
            return;
        }

        var taken = all.Where(e => e.Slug is not null).Select(e => e.Slug!).ToHashSet(StringComparer.Ordinal);
        foreach (var environment in all.Where(e => e.Slug is null))
        {
            var slug = DockerEnvironment.UniqueSlug(DockerEnvironment.SlugFrom(environment.Name), taken.Contains);
            taken.Add(slug);
            await db.Environments
                .Where(e => e.Id == environment.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.Slug, slug), cancellationToken);
        }
    }
}
