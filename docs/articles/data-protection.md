# Data protection

`YAF.Persistence.EfCore` encrypts classified members at rest. A database dump, a backup, a replica or a role that reads the tables sees ciphertext for every secret and every personal member that is not stored in clear by decision. Nothing in the domain or the application encrypts: the classification on the memento interface decides, and the repository base and the read-model helpers apply it on every save and load.

The pieces:

- **Classification** on the memento members decides which members are encrypted, and with which key.
- **Key rings** by purpose, in `YAF.Infrastructure`, hold the keys that encrypt values, hash searchable values and wrap subject keys.
- **Subject keys** give each data subject a data key of its own. Destroying it is the crypto-shredding step of erasure.
- **Re-encryption** moves stored values to a new key, so a key can be rotated without downtime.

The snippets come from the sample's Catalog service, whose sessions have speakers: a speaker's email address and given name are encrypted with the speaker's key, and the family name is stored in clear so that the store can sort the speaker list by it. The tables and the repositories are described in [Persistence](persistence.md).

## What is protected

The treatment at rest follows from the classification of the memento member, or of its type (`EmailAddress` is personal contact data by its type):

| Classification | At rest |
|---|---|
| `[SecretData]` | Encrypted with the `encryption` key ring |
| `[SensitivePersonalData]` | Encrypted with the data subject's key when the memento implements <xref:YAF.Domain.Mementos.IDataSubjectOwnedMemento>, else with the key ring |
| `[PersonalData]` | Encrypted with the data subject's key on an `IDataSubjectOwnedMemento`, with the key ring on a memento marked <xref:YAF.Domain.Mementos.NoDataSubjectAttribute>. In clear only with <xref:YAF.Core.Classification.StoredInClearAttribute> |
| `[InternalData]`, `[PublicData]` | Clear |

A memento with personal members either implements `IDataSubjectOwnedMemento`, whose `DataSubjectId` the domain fills in its snapshot, or is marked `[NoDataSubject("reason")]`; analyzer [`YAF2012`](analyzers.md#yaf2012) refuses one that does neither. `[StoredInClear("reason")]` keeps a `[PersonalData]` member an ordinary column, for a member the store must sort or search by prefix; [`YAF2008`](analyzers.md#yaf2008) refuses it on a sensitive or secret member. A member stored in clear is readable in every dump and backup, and destroying the subject key does not reach it.

The speaker's memento shows the three cases: a searchable email address, an encrypted given name and a family name stored in clear:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Domain/Sessions/Speaker.Memento.cs)]

## The storage shape

The data class stays a one-line declaration:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/DataModel/SpeakerData.cs)]

For a protected member `Email` the generator emits:

- `EmailProtected`, a mapped `string?` (column `email_protected`) that holds the ciphertext;
- `EmailHash`, a mapped `string?` (column `email_hash`, length 80), only when the member is <xref:YAF.Core.Classification.SearchableAttribute>;
- `Email`, of the member's own type, which implements the memento member and is never mapped. Clear text cannot reach a column.

An `IDataSubjectOwnedMemento` also gets an unmapped `IsErased`. The generated code converts a value to UTF-8 bytes and back without reflection, for `string`, `byte[]`, `EmailAddress`, `Currency` and `Percentage` and their nullable forms; [`YAF5002`](analyzers.md#yaf5002) refuses a protected member of another type.

`ApplyYafModel` gives each `…Protected` column the length of its member's longest ciphertext. For `EmailAddress`, `Currency` and `Percentage` that length follows from the type. A `string` or `byte[]` member has no length of its own: state its clear maximum with `HasMaxLength` on the `…Protected` property, in characters for a `string` and in bytes for a `byte[]`, and `ApplyYafModel` replaces it with the ciphertext's length. Without it the model check fails and names the property. The sample states the given name's:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/Configuration/SessionDataConfiguration.cs#entity-configuration)]

## Where values are encrypted and decrypted

**Repositories.** The repository base encrypts the whole graph of an aggregate in `AddAsync` and `UpdateAsync`, right after the snapshot, and decrypts it in `FindAsync` and `ListAsync`, before the restore. Each is one batch: the reader is closed first, then the subject keys the batch needs are resolved in one query per tenant. The tenant of a value is the aggregate root's. A value whose clear bytes did not change since the load keeps its stored text and hash, so the save writes no change for it. A context gets the <xref:YAF.Application.Security.Protection.IFieldProtector> that does this when one of its `DbSet` properties reaches a data class with protected members, or when it implements <xref:YAF.Persistence.EfCore.Protection.ISubjectKeysDbContext>. A repository of a protected data class in a context without one throws `InvalidOperationException` instead of saving clear text.

**Read models.** A query handler that reads protected members selects their stored text into members of its row type marked <xref:YAF.Persistence.EfCore.Protection.ProtectedAttribute>, and materialises the query with `ToUnprotectedListAsync` or `FirstOrDefaultUnprotectedAsync` of <xref:YAF.Persistence.EfCore.Protection.UnprotectedQueryableExtensions>. The helpers add the data object's id and tenant to the projection, run the query, and decrypt the rows in one batch. A projection they cannot resolve throws `NotSupportedException` naming the member. Materialised any other way, the row would hold ciphertext; analyzer [`YAF5001`](analyzers.md#yaf5001) refuses that. The analyzer sees only a read whose nearest lambda is the selector of a `Queryable.Select`: it misses a read in a nested lambda, in `SelectMany`, `Join` or `GroupBy`, and in query syntax. The read-model helpers still check the projection at run time; materialised any other way, such a read returns ciphertext. The sample's `SessionReadModel.ListSpeakersAsync` sorts and pages the speakers by the family name, which is stored in clear, and reads the email address and the given name through `ToUnprotectedListAsync`.

**Searching.** Sorting, ranges and substring search on a protected member are not possible in the store. A `[Searchable]` member can be compared for equality in a specification: <xref:YAF.Persistence.EfCore.Specifications.SpecificationTranslator>`.Translate<TMemento, TData>(specification, lookupHasher)` rewrites `x.Email == value` into a comparison of `EmailHash` with the value's hash under every key of the `lookup` ring, so a rotation of that ring needs no outage. The value is normalised to Unicode NFC, trimmed and lower-cased before it is hashed. Any other use of a protected member throws `NotSupportedException` naming it. A member under a subject key that is made `[Searchable]` later gets its hash only when its value next changes: re-encryption does not add it, so until then an equality does not find the row. The repository base's `ListAsync` and `AnyAsync` use this overload; a read model that translates a specification itself passes the <xref:YAF.Infrastructure.Cryptography.ILookupHasher> it injects.

## The stored format

A stored value is `yaf1:<key id>:<base64url(nonce ‖ ciphertext ‖ tag)>`: AES-256-GCM with a random 12-byte nonce and a 16-byte tag. `yaf1` names the suite, and no algorithm can be chosen in the settings. A value under a subject key carries the key id `s.` followed by that key's id as 32 hexadecimal digits, which no key id of a ring can be. A lookup hash is `<key id>:<base64url(HMAC-SHA-256)>` under the `lookup` ring.

The associated data is the member's logical field id, the row id and the tenant id, so a ciphertext copied to another field, row or tenant does not decrypt. The field id is `<memento type>.<member>` as written in source, such as `Speaker.IMemento.Email`. Table and column names are not part of it, so a rename migration leaves stored values readable. When the memento type or the member is renamed, pin the old id with <xref:YAF.Core.Classification.FieldIdAttribute>: the values stored under it stay readable only through that id.

A value without the `yaf1:` prefix, in a column that held clear text before its member was classified, is read as stored and encrypted on its next save. A value with the prefix that does not decrypt is never returned in its place:

- a key id the ring does not hold throws `CryptographicException` and records the security event `crypto.key_missing`;
- a value that does not authenticate under its key and associated data throws and records `crypto.decrypt_failed`.

## Key rings

<xref:YAF.Application.Security.Protection.IKeyRing> keeps one ring per purpose (<xref:YAF.Application.Security.Protection.KeyPurposes>): `encryption`, `lookup`, `redaction`, `api-key-pepper`, `messaging` and `audit`. A key serves one purpose only: the encryption key never hashes and the lookup key never encrypts. Each ring has one current key, which encrypts and hashes new values; every key of the ring still decrypts. A key is 256 random bits, base64 in the configuration, under an id of `[a-z0-9-]{1,32}`. A key's value never changes in place: a new key gets a new id.

`AddYafEncryption`, which `AddYafInfrastructure` calls, registers the rings and their <xref:YAF.Application.Security.Protection.IKeyProvider>. The provider `configuration` reads the keys from `Encryption:Keys:<purpose>:<id>` and the current key ids from `Encryption:Current:<purpose>`. The keys are secrets: they come from the secret store or the environment, never from a committed file.

A ring is required only when a registered component uses it: field protection requires `encryption` and `lookup`. The startup check `key-rings` stops the host, naming the key, when a required ring has no current key, when its current key is not 256 bits, or when two rings hold the same key material. In Development a required ring without a current key gets a random key for the process when `Encryption:AllowEphemeralKey` is `true`, with the warning event 5004 `EphemeralKeyGenerated`. Values protected under it cannot be read by another process. The switch is an unsafe option (see [Unsafe switches](configuration.md#unsafe-switches)): outside Development no ring gets a random key, acknowledged or not. A migrator host requires no ring, since it never encrypts. The sample's Catalog API turns the switch on in its Development settings:

[!code-json[](../../samples/conference/src/Services/Catalog/Api/appsettings.Development.json)]

## Subject keys

A context that implements `ISubjectKeysDbContext` keeps one data key per data subject and tenant in the table `yaf_subject_keys`: 32 random bytes, wrapped by the `encryption` ring, with its id, tenant, subject, creation time and destruction time. `ApplyYafModel` maps <xref:YAF.Persistence.EfCore.Protection.SubjectKeyRow> for such a context, and the next migration creates the table. The rows belong to tenants, so the migration also calls `EnableYafRowLevelSecurity("yaf_subject_keys")`. Implement the interface on the unit-of-work context, as the sample does:

[!code-csharp[](../../samples/conference/src/Services/Catalog/Infrastructure/Persistence/CatalogDbContext.cs#context)]

The key of a new subject is created when its first value is encrypted, in the context's current transaction, so a rolled-back save leaves no key behind; outside a transaction no key can be created. A read creates no key. Unwrapped keys read from the table are cached in the instance for `Encryption:SubjectKeyCacheSeconds` (60 by default), and an entry's bytes are zeroed when it leaves the cache.

## Erasure by destroying the subject key

<xref:YAF.Persistence.EfCore.Protection.ISubjectKeys>`.DestroyAsync(subject, ct)` destroys the subject's key in the execution context's tenant: it sets the destruction time, overwrites the wrapped key with an empty value, evicts the key from this instance's cache and records the security event `crypto.subject_key_destroyed`. Other instances stop using the key when their cache entry expires. Destroying a key cannot be undone.

A value under a destroyed key reads as the member's default, and the memento's `IsErased` is set; an aggregate root restored from it reports `IsErased`, and a read-model helper returns `null` for the member. The ciphertext stays where it is: in the row, in soft-deleted rows, in the audit trail's `changes`, which record a protected member's ciphertext, and in backups. Without the key none of it can be read again, and a subject who returns gets a new key, under which the old values do not decrypt. The next re-encryption pass clears the lookup hashes of erased values.

Destroying the key renders data permanently unintelligible to whoever holds the stored values, as long as every copy of the key is gone, key-store backups included, and the algorithm stays unbroken. Regulators treat encrypted data as personal data while a key to it exists, and no general statement equates destroying a key with erasure. Use shredding for the copies that cannot be changed, such as append-only stores and backups, and delete or overwrite the rows that can. Whether this meets an obligation is the controller's assessment; YAF describes the control, and makes no claim about it beyond that.

Destroying the key does not reach:

- a member stored in clear, a member encrypted with the key ring and a lookup hash, in their row: they are erased by overwriting or deleting the row;
- the user ids that the stamps (`created_by`, `modified_by`) and security events carry. These are pseudonymous personal data, which stay until their store's retention ends.

## Data shared across tenants

Protected values belong to a tenant, so the startup check `protected-data` stops a host whose context reaches a data class with protected members that is marked <xref:YAF.Persistence.EfCore.SharedAcrossTenantsAttribute>. Data that every tenant reads, such as the credentials of a service whose exchange rates are cached for all tenants, may still be protected: the class declares it with <xref:YAF.Persistence.EfCore.SharedAcrossTenantsAttribute.ProtectedData>. The declaration is a design choice made per class, visible in its code and in the review list of the shared classes, not an unsafe option, so it is allowed in every environment:

[!code-csharp[](../../tests/Persistence.EfCore.PostgreSql.Tests/Protection/SharedProtectedDataTests.cs#shared-protected-data)]

Such a class may hold key-ring members only: `[SecretData]` members and the personal members of a memento marked `[NoDataSubject("reason")]`. A member that needs a data subject's key still fails the start, since that key belongs to a tenant.

**Its key.** The values are encrypted with the `encryption` ring. The tenant part of the associated data holds the empty tenant id, 16 zero bytes, as a fixed filler; the format and the suite do not change, and no tenant id is reserved. The logical field id is unique per class, so it keeps shared values and tenant-owned values apart: a value copied from a shared row into a tenant's row does not decrypt, nor the reverse. The repository base, the read-model helpers and the re-encryption pass all use the empty tenant id for such a class, and its values rotate with the ring like any other. A value that does not decrypt records `crypto.decrypt_failed` without a tenant.

**Its personal data.** The rows belong to no data subject and have no subject key, so no subject erasure reaches them and nothing is crypto-shredded. No eraser exists for them. Their personal data leaves only through the class's `[Retention]` purge, which deletes or anonymises the rows.

## Rotating a key

Rotate a key of the `encryption` or the `lookup` ring in three deployments, so that no instance meets a key it does not have:

1. Add the new key to `Encryption:Keys:<purpose>` on every instance. The current key does not change.
2. Set `Encryption:Current:<purpose>` to the new key's id. New values are written under it. The cron job `yaf.reencrypt` rewrites the old values at its next run (see below).
3. When the re-encryption reports zero for the purpose, remove the old key.

Adding a key and making it current in one deployment fails while old and new instances overlap: an old instance meets values under a key it does not hold, which throws and records `crypto.key_missing`.

<xref:YAF.Persistence.EfCore.Protection.IReEncryption>`.RunAsync(ct)` runs one pass. It runs as the system principal in a cross-tenant elevation with the reason `re-encryption`, over every entity type of the context with protected members, soft-deleted rows included, in batches of 500 by id. It rewrites a value under a key that is not the current one of its ring, a value stored before its member was protected, and a lookup hash that is missing or not under the current `lookup` key. It does not rewrite values under a subject key: it re-wraps the subject keys under the current `encryption` key instead, which leaves those values readable. Each row is written with a guarded update, which changes it only while it still holds the text the pass read, so a concurrent write wins. Cancelling stops the pass between batches; what is written stays written. `RunAsync` returns how many values are left; `CountRemainingAsync` counts them without rewriting any.

In a host with jobs (`AddYafJobs`), the cron job `yaf.reencrypt` runs the pass every night at 02:30, schedule `0 30 2 * * *`, in the time zone `Cron:TimeZone` (UTC by default). Its schedule is changed with `Cron:Jobs:yaf.reencrypt:Schedule`, and `Cron:Jobs:yaf.reencrypt:Enabled` set to `false` turns it off. Each run schedules one job of the queue `maintenance`, with a timeout of one day; while one is pending or running, a run schedules none. A pass that leaves values, such as ones an instance still on the old key wrote meanwhile, is followed by another after five minutes, until a pass leaves none. A host without jobs runs `RunAsync` itself.

Each pass reports what it leaves, by purpose:

- the gauge `yaf.crypto.reencrypt.remaining` with the tag `purpose`, and log event 2009 `ReEncryptionRemaining`;
- the readiness check `yaf.reencryption.<Context>`, tagged `ready`, which is degraded while the last pass or count of this instance left values; an instance that ran neither reports healthy. The count is kept per instance, not shared: the job runs on one instance, so an instance whose own last pass left values stays degraded after another instance finished the work, until its own next pass or count;
- the security event `crypto.key_rotated` for a purpose of which the pass rewrote at least one value and left none: the old key of that ring may then be removed.

## Rules

1. To protect a member, classify it on the memento interface. Never encrypt a value in domain or application code, and never write a `…Protected` or `…Hash` property yourself.
2. A memento with personal members implements `IDataSubjectOwnedMemento`, or is marked `[NoDataSubject("reason")]` when the data belongs to no single person.
3. `[StoredInClear("reason")]` only on a `[PersonalData]` member that the store must sort or search by prefix, with a reason from the spec. Never classify personal data `[InternalData]` or `[PublicData]` to make a query easier.
4. A `string` or `byte[]` protected member states its clear maximum with `HasMaxLength` on its `…Protected` property.
5. Read protected members in a read model only through `[Protected]` row members and `ToUnprotectedListAsync` or `FirstOrDefaultUnprotectedAsync`.
6. Compare a protected member only for equality, and only when it is `[Searchable]`.
7. Rename a memento type or a protected member only with a `[FieldId]` pin of the old id. Never edit or remove a line of `fields.approved.txt`.
8. Keys come from the secret store, one set per purpose, never from code, tests or committed settings. Never change a key's value under an existing id.
9. Rotate in three deployments, and remove an old key only once re-encryption reports zero for its purpose.
10. Destroy a subject key only after the erasure's other steps: it cannot be undone.

## Configuration

| Key | Default | What it does |
|---|---|---|
| `Encryption:KeyProvider` | `configuration` | The key provider that supplies the rings. A provider no package registered fails startup, naming the key |
| `Encryption:Keys:<purpose>:<id>` | none | A key of a ring: base64 of 32 random bytes. Secret. A value that is not base64, or an id outside `[a-z0-9-]{1,32}`, fails startup naming the key |
| `Encryption:Current:<purpose>` | none | The id of the ring's current key. A required ring without a usable current key fails startup, naming this key |
| `Encryption:AllowEphemeralKey` | `false` | Unsafe. In Development, a required ring without a current key gets a random key for the process |
| `Encryption:SubjectKeyCacheSeconds` | `60` | How long an unwrapped subject key stays in an instance's memory. At least 1 |

The settings are fixed at startup, which is why a rotation takes deployments. All of them are listed in the [configuration reference](../reference/configuration-reference.md), the metric and the log events in the [telemetry reference](../reference/telemetry-reference.md).

## Testing it

- Approve the field ids of the service's protected members. <xref:YAF.Testing.FieldIdAssert>`.MatchesApproved` compares them with `fields.approved.txt` next to the test, and fails on an id that changed or disappeared without a pin. The sample's `FieldIdApprovalTests` does this for the Catalog service.
- Check the stored text with SQL (`Database.SqlQuery`), never through a LINQ projection of a `…Protected` column, which `YAF5001` refuses in test code too. The sample's `SpeakerProtectionTests` saves a session with a speaker and checks that the email address and the given name start with `yaf1:s.` and do not contain the clear value, that the email address has a hash, and that the family name is stored in clear.
- Check that an aggregate round-trips through the repository with its protected members, and that `yaf_subject_keys` is under row-level security: another tenant sees neither the row nor its key.
- Tests generate their keys at run time. The integration-test factory of `YAF.Testing.Integration` gives the app a random 256-bit key for every purpose, under the key id `test`, in memory only (see [Integration tests](testing.md#integration-tests)). A key never sits in a test file.
