using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using YAF.Application.Security.Protection;
using YAF.Core.Ids;

namespace YAF.Testing;

/// <summary>
/// A field protector for tests: records the rows it was given and stores each value as <c>fake:&lt;base64url&gt;</c>, so the stored text
/// never shows the clear value as is, but nothing is encrypted. A searchable field's hash is <c>fake:&lt;hex of SHA-256&gt;</c>.
/// <see cref="DestroySubjectKey"/> erases a data subject's values as destroying its key does.
/// </summary>
/// <remarks>
/// The stored text is bound to no field, row or tenant. A field whose clear bytes equal its original keeps its stored text and hash; stored
/// text without the <c>fake:</c> prefix is read as stored, and stored text with it that is not base64url is read as an altered value. Refuses
/// to be created in the Production environment. The fake is not thread-safe.
/// </remarks>
/// <example>
/// <code>
/// var protector = new FakeFieldProtector();
/// protector.DestroySubjectKey(subject);
///
/// await protector.UnprotectAsync([new ProtectedRow(data, tenant)], ct);   // data is now marked erased
/// </code>
/// </example>
public sealed class FakeFieldProtector : IFieldProtector
{
    private const string Prefix = "fake:";

    private readonly List<ProtectedRow> _protected = [];
    private readonly List<ProtectedRow> _unprotected = [];
    private readonly HashSet<DataSubjectId> _destroyed = [];

    /// <summary>Creates a field protector that has recorded no row and destroyed no subject key.</summary>
    /// <param name="environment">The host's environment, when a host creates the fake; <see langword="null"/> in a unit test.</param>
    /// <exception cref="InvalidOperationException"><paramref name="environment"/> is Production.</exception>
    public FakeFieldProtector(IHostEnvironment? environment = null)
    {
        if (environment?.IsProduction() == true)
        {
            throw new InvalidOperationException("FakeFieldProtector is a test double and does not run in the Production environment.");
        }

        Protected = _protected.AsReadOnly();
        Unprotected = _unprotected.AsReadOnly();
    }

    /// <summary>Gets every row passed to <see cref="ProtectAsync"/>, in order.</summary>
    public IReadOnlyList<ProtectedRow> Protected { get; }

    /// <summary>Gets every row passed to <see cref="UnprotectAsync"/>, in order.</summary>
    public IReadOnlyList<ProtectedRow> Unprotected { get; }

    /// <summary>
    /// Destroys the key of <paramref name="subject"/>: from now on its <see cref="FieldProtection.SubjectKey"/> fields unprotect to
    /// <see langword="null"/> and mark their object erased.
    /// </summary>
    /// <param name="subject">The data subject whose key to destroy.</param>
    public void DestroySubjectKey(DataSubjectId subject) => _destroyed.Add(subject);

    /// <inheritdoc />
    public Task ProtectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
        {
            _protected.Add(row);
            var data = row.Data;
            for (var field = 0; field < data.ProtectedFields.Count; field++)
            {
                var clear = data.GetClear(field);
                if (row.Originals is { } originals && Same(clear, originals[field]))
                {
                    continue;
                }

                data.SetStored(field, clear is null ? null : Prefix + Base64Url.EncodeToString(clear));
                data.SetHash(field, clear is null || !data.ProtectedFields[field].Searchable
                    ? null
                    : Prefix + Convert.ToHexStringLower(SHA256.HashData(clear)));
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task UnprotectAsync(IReadOnlyList<ProtectedRow> rows, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var row in rows)
        {
            _unprotected.Add(row);
            var data = row.Data;
            var erased = data.DataSubject is { } subject && _destroyed.Contains(subject);
            for (var field = 0; field < data.ProtectedFields.Count; field++)
            {
                var stored = data.GetStored(field);
                if (erased && stored is not null && data.ProtectedFields[field].Protection == FieldProtection.SubjectKey)
                {
                    data.SetClear(field, null);
                    data.MarkErased();
                    continue;
                }

                data.SetClear(field, stored switch
                {
                    null => null,
                    _ when stored.StartsWith(Prefix, StringComparison.Ordinal) => Decode(stored),
                    _ => Encoding.UTF8.GetBytes(stored),
                });
            }
        }

        return Task.CompletedTask;
    }

    private static byte[] Decode(string stored)
    {
        try
        {
            return Base64Url.DecodeFromChars(stored.AsSpan(Prefix.Length));
        }
        catch (FormatException exception)
        {
            throw new CryptographicException("The stored value was altered.", exception);
        }
    }

    private static bool Same(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);
}
