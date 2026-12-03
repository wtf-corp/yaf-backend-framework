using System.Reflection;
using YAF.Application.Registration;

namespace YAF.Application.Authorization;

/// <summary>The access rule a request type declares by its authorization marker, read once per type.</summary>
/// <param name="Marker">The type's one marker; <see langword="null"/> for none or more than one, which is refused as undeclared.</param>
/// <param name="Name">The request's type name; for a stream query, the query's rather than that of the request that carries it.</param>
internal sealed record RequestAccess(Attribute? Marker, string Name)
{
    /// <summary>Reads the marker of <paramref name="request"/>, or of the stream query it carries.</summary>
    /// <param name="request">The request type the pipeline is closed over.</param>
    public static RequestAccess Of(Type request)
    {
        var declaring = request.IsGenericType && request.GetGenericTypeDefinition() == typeof(StreamQueryRequest<>)
            ? request.GetGenericArguments()[0]
            : request;
        Attribute?[] markers =
        [
            declaring.GetCustomAttribute<AllowAnonymousRequestAttribute>(inherit: false),
            declaring.GetCustomAttribute<SystemOnlyAttribute>(inherit: false),
            declaring.GetCustomAttribute<UserScopedAttribute>(inherit: false),
            declaring.GetCustomAttribute<RequiresPermissionAttribute>(inherit: false),
        ];
        var declared = markers.OfType<Attribute>().ToArray();
        return new(declared.Length == 1 ? declared[0] : null, declaring.Name);
    }
}
