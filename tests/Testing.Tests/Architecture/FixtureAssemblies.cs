using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;

namespace Testing.Tests.Architecture;

// Writes assemblies that hold nothing but a name and assembly references, which is all the reference rules read, and loads them into a
// collectible context of their own, so that each test can have its own "Acme.Domain". Each file is named by a hash of its name and
// references, has the same bytes on every run, and is written once and kept: a virus scanner checks a new executable for seconds.
internal sealed class FixtureAssemblies : IDisposable
{
    private static readonly string s_directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "architecture-fixtures")).FullName;

    private readonly AssemblyLoadContext _context = new("ArchitectureFixtures", isCollectible: true);

    public Assembly Write(string name, params string[] references)
    {
        var identity = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', [name, .. references]))).AsSpan(0, 16));
        var path = Path.Combine(s_directory, $"{identity:N}.dll");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, Image(name, references, identity));
        }

        return _context.LoadFromAssemblyPath(path);
    }

    public void Dispose() => _context.Unload();

    private static byte[] Image(string name, string[] references, Guid identity)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString(name + ".dll"), metadata.GetOrAddGuid(identity), default, default);
        metadata.AddAssembly(metadata.GetOrAddString(name), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
        metadata.AddTypeDefinition(
            default, default, metadata.GetOrAddString("<Module>"), default,
            MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
        foreach (var reference in references)
        {
            metadata.AddAssemblyReference(metadata.GetOrAddString(reference), new Version(1, 0, 0, 0), default, default, 0, default);
        }

        var image = new BlobBuilder();
        new ManagedPEBuilder(
            PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder(),
            deterministicIdProvider: _ => new BlobContentId(identity, 1)).Serialize(image);
        return image.ToArray();
    }
}
