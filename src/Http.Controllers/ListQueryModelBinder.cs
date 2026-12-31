using Microsoft.AspNetCore.Mvc.ModelBinding;
using YAF.Http.Collections;

namespace YAF.Http.Controllers;

// 08 §3 Collections: binds an action's ListQuery parameter as minimal APIs bind a handler's, from the query UseYafHttp accepted, and throws
// as they do on an endpoint without [ListQuery].
internal sealed class ListQueryModelBinder : IModelBinder
{
    public async Task BindModelAsync(ModelBindingContext bindingContext)
    {
        ArgumentNullException.ThrowIfNull(bindingContext);
        bindingContext.Result = ModelBindingResult.Success(await ListQuery.BindAsync(bindingContext.HttpContext).ConfigureAwait(false));
    }

    internal sealed class Provider : IModelBinderProvider
    {
        private readonly ListQueryModelBinder _binder = new();

        public IModelBinder? GetBinder(ModelBinderProviderContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return context.Metadata.ModelType == typeof(ListQuery) ? _binder : null;
        }
    }
}
