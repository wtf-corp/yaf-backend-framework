using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;

namespace Testing.Tests.Architecture;

// Writes assemblies that hold nothing but a name and assembly references, which is all the reference rules read, or one class as well, for
// the shape rules, and loads them into a collectible context of their own, so that each test can have its own "Acme.Domain". Each file is
// named by a hash of what it holds, has the same bytes on every run, and is written once and kept: a virus scanner checks a new executable
// for seconds. The hash covers a format version too, which changes with Image, so that a file written by an older Image is not reused.
internal sealed class FixtureAssemblies : IDisposable
{
    private const string FormatVersion = "2";

    private static readonly string s_directory = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "architecture-fixtures")).FullName;

    private readonly AssemblyLoadContext _context = new("ArchitectureFixtures", isCollectible: true);

    public Assembly Write(string name, params string[] references) => Write(name, references, null);

    // The assembly is named as the class's namespace. The class has no members and implements the generic contract, if any, with object for
    // each type argument: a type that could not be loaded, and need not be, since the rules read only its name, attributes and contract.
    public Assembly WriteClass(string @namespace, string name, TypeAttributes attributes, Type? contract = null) =>
        Write(
            @namespace,
            contract is null ? ["System.Runtime"] : ["System.Runtime", contract.Assembly.GetName().Name!],
            (name, attributes, contract));

    // The assembly is named as the namespace. The class implements IIntegrationEvent of YAF.Core and derives from Missing.Base of an
    // assembly that does not exist, so the runtime cannot load it.
    public Assembly WriteUnloadableContract(string @namespace, string name)
    {
        var identity = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', FormatVersion, "unloadable-contract", @namespace, name)))
            .AsSpan(0, 16));
        var path = Path.Combine(s_directory, $"{identity:N}.dll");
        if (!File.Exists(path))
        {
            var metadata = new MetadataBuilder();
            metadata.AddModule(0, metadata.GetOrAddString(@namespace + ".dll"), metadata.GetOrAddGuid(identity), default, default);
            metadata.AddAssembly(metadata.GetOrAddString(@namespace), new Version(1, 0, 0, 0), default, default, 0, AssemblyHashAlgorithm.None);
            metadata.AddTypeDefinition(
                default, default, metadata.GetOrAddString("<Module>"), default,
                MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            var core = metadata.AddAssemblyReference(metadata.GetOrAddString("YAF.Core"), new Version(1, 0, 0, 0), default, default, 0, default);
            var missing = metadata.AddAssemblyReference(metadata.GetOrAddString("Missing"), new Version(1, 0, 0, 0), default, default, 0, default);
            var definition = metadata.AddTypeDefinition(
                TypeAttributes.Public | TypeAttributes.Sealed, metadata.GetOrAddString(@namespace), metadata.GetOrAddString(name),
                metadata.AddTypeReference(missing, metadata.GetOrAddString("Missing"), metadata.GetOrAddString("Base")),
                MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            metadata.AddInterfaceImplementation(
                definition,
                metadata.AddTypeReference(core, metadata.GetOrAddString("YAF.Core.Messaging"), metadata.GetOrAddString("IIntegrationEvent")));
            var image = new BlobBuilder();
            new ManagedPEBuilder(
                PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder(),
                deterministicIdProvider: _ => new BlobContentId(identity, 1)).Serialize(image);
            File.WriteAllBytes(path, image.ToArray());
        }

        return _context.LoadFromAssemblyPath(path);
    }

    public void Dispose() => _context.Unload();

    private Assembly Write(string name, string[] references, (string Name, TypeAttributes Attributes, Type? Contract)? declared)
    {
        string[] parts = declared is var (type, attributes, contract)
            ? [FormatVersion, name, .. references, type, $"{attributes}", $"{contract}"]
            : [FormatVersion, name, .. references];
        var identity = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', parts))).AsSpan(0, 16));
        var path = Path.Combine(s_directory, $"{identity:N}.dll");
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, Image(name, references, declared, identity));
        }

        return _context.LoadFromAssemblyPath(path);
    }

    private static byte[] Image(string name, string[] references, (string Name, TypeAttributes Attributes, Type? Contract)? declared, Guid identity)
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

        if (declared is var (type, attributes, contract))
        {
            // The first reference is System.Runtime, the second the contract's assembly.
            var objectType = metadata.AddTypeReference(
                MetadataTokens.AssemblyReferenceHandle(1), metadata.GetOrAddString("System"), metadata.GetOrAddString("Object"));
            var definition = metadata.AddTypeDefinition(
                attributes, metadata.GetOrAddString(name), metadata.GetOrAddString(type), objectType,
                MetadataTokens.FieldDefinitionHandle(1), MetadataTokens.MethodDefinitionHandle(1));
            if (contract is not null)
            {
                var signature = new BlobBuilder();
                var arguments = new BlobEncoder(signature).TypeSpecificationSignature().GenericInstantiation(
                    metadata.AddTypeReference(
                        MetadataTokens.AssemblyReferenceHandle(2), metadata.GetOrAddString(contract.Namespace!), metadata.GetOrAddString(contract.Name)),
                    contract.GetGenericArguments().Length,
                    isValueType: false);
                for (var argument = 0; argument < contract.GetGenericArguments().Length; argument++)
                {
                    arguments.AddArgument().Type(objectType, isValueType: false);
                }

                metadata.AddInterfaceImplementation(definition, metadata.AddTypeSpecification(metadata.GetOrAddBlob(signature)));
            }
        }

        var image = new BlobBuilder();
        new ManagedPEBuilder(
            PEHeaderBuilder.CreateLibraryHeader(), new MetadataRootBuilder(metadata), new BlobBuilder(),
            deterministicIdProvider: _ => new BlobContentId(identity, 1)).Serialize(image);
        return image.ToArray();
    }
}
