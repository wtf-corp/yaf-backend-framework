using Microsoft.EntityFrameworkCore;
using YAF.Application.Security.Protection;
using YAF.Domain.ValueObjects;
using YAF.Persistence.EfCore.Conventions;

namespace YAF.Persistence.EfCore.Protection;

/// <summary>
/// Maps the columns and tables of field protection (<c>05</c> §6). Each <c>…Protected</c> column of a data class that implements
/// <see cref="IProtectedData"/> gets the length of its member's longest <c>yaf1</c> value, each <c>…Hash</c> column length 80 (<c>05</c> §2).
/// A context that implements <see cref="ISubjectKeysDbContext"/> gets <c>yaf_subject_keys</c>; its column names are set here, so the table
/// is the same under any naming convention.
/// </summary>
internal static class ProtectionModel
{
    // "yaf1:" (5) + a key id of at most 32 characters + ":" + base64url of a 12-byte nonce, a 32-byte key and a 16-byte tag (80) is 118.
    private const int WrappedKeyMaxLength = 200;

    // A key id of at most 32 characters, ":" and 43 characters of base64url.
    private const int HashMaxLength = 80;

    // The longest invariant text of a decimal: 29 digits, a sign and a decimal point.
    private const int PercentageMaxLength = 31;

    // The most UTF-8 bytes a character of a text takes, counted for a char of a .NET string.
    private const int BytesPerCharacter = 3;

    public static void Apply(ModelBuilder modelBuilder, YafDbContext context)
    {
        MapProtectedColumns(modelBuilder);
        if (context is not ISubjectKeysDbContext)
        {
            return;
        }

        modelBuilder.Entity<SubjectKeyRow>(row =>
        {
            row.ToTable("yaf_subject_keys");
            row.HasKey(key => key.Id);
            row.Property(key => key.Id).HasColumnName("id").ValueGeneratedNever();
            row.Property(key => key.TenantId).HasColumnName("tenant_id");
            row.Property(key => key.SubjectId).HasColumnName("subject_id");
            row.Property(key => key.WrappedKey).HasColumnName("wrapped_key").HasMaxLength(WrappedKeyMaxLength);
            row.Property(key => key.CreatedAt).HasColumnName("created_at");
            row.Property(key => key.DestroyedAt).HasColumnName("destroyed_at");
            row.HasIndex(key => new { key.TenantId, key.SubjectId })
                .IsUnique()
                .HasFilter("destroyed_at IS NULL")
                .HasDatabaseName("ux_yaf_subject_keys_tenant_subject");
        });
    }

    // For each protected member X of a data class, the generated XProtected and XHash, declared on the entity type, X being unmapped. The
    // length an app set on XProtected is the clear length of a string or byte[] member and is replaced; one without it keeps none, so the
    // model check names XProtected.
    private static void MapProtectedColumns(ModelBuilder modelBuilder)
    {
        var entityTypes = modelBuilder.Model.GetEntityTypes()
            .Where(entityType => typeof(IProtectedData).IsAssignableFrom(entityType.ClrType))
            .ToList();
        foreach (var entityType in entityTypes)
        {
            foreach (var member in entityType.ClrType.GetProperties())
            {
                if (entityType.FindProperty(member.Name) is not null
                    || entityType.FindDeclaredProperty(member.Name + "Protected") is not { } stored
                    || stored.ClrType != typeof(string))
                {
                    continue;
                }

                if (ClearBytes(member.PropertyType, stored.GetMaxLength()) is { } bytes)
                {
                    stored.SetMaxLength(CiphertextLength(bytes));
                }

                entityType.FindDeclaredProperty(member.Name + "Hash")?.SetMaxLength(HashMaxLength);
            }
        }
    }

    // The most UTF-8 bytes of the member's clear value, or null when nothing states it.
    private static int? ClearBytes(Type type, int? statedLength)
        => type == typeof(EmailAddress) ? TypedMemberConventions.EmailAddressMaxLength * BytesPerCharacter
            : type == typeof(Currency) ? TypedMemberConventions.CurrencyMaxLength * BytesPerCharacter
            : type == typeof(Percentage) ? PercentageMaxLength * BytesPerCharacter
            : type == typeof(string) ? statedLength * BytesPerCharacter
            : type == typeof(byte[]) ? statedLength
            : null;

    // "yaf1:" (5), a key id of at most 34 characters, ":" and base64url without padding of the 12-byte nonce, the value and the 16-byte tag.
    private static int CiphertextLength(int clearBytes) => 40 + (((4 * (clearBytes + 28)) + 2) / 3);
}
