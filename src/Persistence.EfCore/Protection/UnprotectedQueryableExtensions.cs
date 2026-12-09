using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.Extensions.DependencyInjection;
using YAF.Application.Security.Protection;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Materialises a read-model query whose row type has <see cref="ProtectedAttribute"/> members (<c>05</c> §3, §6 Read models): the query runs,
/// and the stored texts it read are replaced with their clear values, for all rows in one batch.
/// </summary>
/// <remarks>
/// The query ends with a <c>Select</c> that constructs the row, through its constructor, its initializer or both. Each protected member is
/// filled, exactly once, from the stored text of a protected member of a data class (<c>EmailProtected</c> for <c>Email</c>); a constructor
/// argument fills the member of the same name. The helpers read that data object's id and tenant id with it, so the value is checked against
/// its associated data. A projection they cannot resolve is refused with a <see cref="NotSupportedException"/> naming the member: a protected
/// member never holds stored text. A <c>Select</c> whose whole body is a stored text (<c>c =&gt; c.EmailProtected</c>), also through a
/// conversion, and a member filled from a nested construction (<c>new</c> or an initializer, at any depth) that reads a stored text among its
/// arguments or assignments are refused too. Filter, sort and page before the <c>Select</c>; a protected member can be compared only for
/// equality, and only through a specification (<c>05</c> §3).
/// <para>
/// Not analysed: a stored text wrapped in a call or an operator (<c>c.EmailProtected.Trim()</c>), which cannot be told apart from a test on
/// it such as <c>c.EmailProtected != null</c>; and a query that does not end with the <c>Select</c>, whose rows run as they are when the row
/// type has no protected member. Writing neither is the caller's part.
/// </para>
/// </remarks>
/// <example>
/// <code language="csharp">
/// internal sealed record SpeakerRow(Guid Id, string FamilyName, [property: Protected] string? Email);
///
/// var rows = await db.Speakers.AsNoTracking()
///     .OrderBy(speaker => speaker.FamilyName)
///     .Skip(page.Offset).Take(page.Limit)
///     .Select(speaker => new SpeakerRow(speaker.Id, speaker.FamilyName, speaker.EmailProtected))
///     .ToUnprotectedListAsync(ct);
/// </code>
/// </example>
public static class UnprotectedQueryableExtensions
{
    /// <summary>Runs the query and returns its rows with the clear value of each protected member.</summary>
    /// <typeparam name="T">The row type.</typeparam>
    /// <param name="query">An EF Core query of a <see cref="YafDbContext"/> that ends with the <c>Select</c> constructing the row.</param>
    /// <param name="ct">Cancels the query and the key lookup.</param>
    /// <returns>The rows. A value whose data subject's key was destroyed is <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">A protected member of <typeparamref name="T"/> is not filled from the stored text of a protected
    /// member, or a member that is filled from one is not marked <see cref="ProtectedAttribute"/>, or it is filled from a protected
    /// <c>byte[]</c> member; or the <c>Select</c> returns a stored text as its whole body, or fills a member with a nested construction that
    /// reads one.</exception>
    /// <exception cref="InvalidOperationException">The query is not one of a context that has an <see cref="IFieldProtector"/>.</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">A value does not decrypt
    /// (<see cref="IFieldProtector.UnprotectAsync"/>).</exception>
    public static async Task<List<T>> ToUnprotectedListAsync<T>(this IQueryable<T> query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (ProtectedProjection<T>.Of(query) is not { } projection)
        {
            return await query.ToListAsync(ct).ConfigureAwait(false);
        }

        var slots = await projection.Slots.ToListAsync(ct).ConfigureAwait(false);
        return await projection.RowsAsync(slots, ProtectorOf(query.Provider), ct).ConfigureAwait(false);
    }

    /// <summary>Runs the query for its first row and returns it with the clear value of each protected member.</summary>
    /// <typeparam name="T">The row type.</typeparam>
    /// <param name="query">An EF Core query of a <see cref="YafDbContext"/> that ends with the <c>Select</c> constructing the row.</param>
    /// <param name="ct">Cancels the query and the key lookup.</param>
    /// <returns>The first row, or <see langword="default"/> when the query has none. A value whose data subject's key was destroyed is
    /// <see langword="null"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is <see langword="null"/>.</exception>
    /// <exception cref="NotSupportedException">A protected member of <typeparamref name="T"/> is not filled from the stored text of a protected
    /// member, or a member that is filled from one is not marked <see cref="ProtectedAttribute"/>, or it is filled from a protected
    /// <c>byte[]</c> member; or the <c>Select</c> returns a stored text as its whole body, or fills a member with a nested construction that
    /// reads one.</exception>
    /// <exception cref="InvalidOperationException">The query is not one of a context that has an <see cref="IFieldProtector"/>.</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">A value does not decrypt
    /// (<see cref="IFieldProtector.UnprotectAsync"/>).</exception>
    public static async Task<T?> FirstOrDefaultUnprotectedAsync<T>(this IQueryable<T> query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (ProtectedProjection<T>.Of(query) is not { } projection)
        {
            return await query.FirstOrDefaultAsync(ct).ConfigureAwait(false);
        }

        if (await projection.Slots.FirstOrDefaultAsync(ct).ConfigureAwait(false) is not { } slots)
        {
            return default;
        }

        return (await projection.RowsAsync([slots], ProtectorOf(query.Provider), ct).ConfigureAwait(false))[0];
    }

    // EF Core gives no public way from a query to its context. Its query provider keeps the query compiler, which keeps the factory of the
    // query contexts, and a query context names the context (verified against Microsoft.EntityFrameworkCore 11.0.0). The protector is the
    // one of the application's services the context was created with, as for the repository base; without one, nothing is unprotected.
    internal static IFieldProtector ProtectorOf(IQueryProvider provider)
    {
        const BindingFlags Field = BindingFlags.Instance | BindingFlags.NonPublic;
        var compiler = provider.GetType().GetField("_queryCompiler", Field)?.GetValue(provider);
        var factory = compiler?.GetType().GetField("_queryContextFactory", Field)?.GetValue(compiler) as IQueryContextFactory;
        var context = factory?.Create().Context ?? throw new InvalidOperationException(
            $"The query is not an EF Core query of a {nameof(YafDbContext)}, so its protected members cannot be read.");
        var services = context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
        return services?.GetService<IFieldProtector>() ?? throw new InvalidOperationException(
            $"{context.GetType().Name} has no {nameof(IFieldProtector)}, so the protected members of the query cannot be read. A context gets "
            + "one when one of its DbSet properties reaches a data class with protected fields.");
    }
}
