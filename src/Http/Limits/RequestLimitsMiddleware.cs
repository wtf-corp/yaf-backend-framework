using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Extensions.Options;
using YAF.Application.Errors;
using YAF.Core.Results;

namespace YAF.Http.Limits;

// 08 §6 rows Request body and Request timeout. It runs inside ASP.NET Core's request timeouts middleware, after routing, which has already
// applied an endpoint's own [RequestSizeLimit]; so it sets Http:MaxRequestBodyBytes only for an endpoint without one. A server that offers
// no writable IHttpMaxRequestBodySizeFeature, as TestServer offers none, gets the same limit and the same refusal from here.
internal sealed class RequestLimitsMiddleware(RequestDelegate next, IOptions<HttpOptions> options, IProblemDetailsMapper mapper)
{
    private readonly long _maxRequestBodyBytes = options.Value.MaxRequestBodyBytes;

    public async Task InvokeAsync(HttpContext context)
    {
        var body = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        var endpointLimit = context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>();
        long? limit;
        long? ownLimit = null;
        if (body is { IsReadOnly: false })
        {
            if (endpointLimit is null)
            {
                body.MaxRequestBodySize = _maxRequestBodyBytes;
            }

            limit = body.MaxRequestBodySize;
        }
        else
        {
            // The endpoint's own limit wins, null meaning none, as the server would apply it.
            limit = ownLimit = endpointLimit is null ? _maxRequestBodyBytes : endpointLimit.MaxRequestBodySize;
        }

        // A declared length over the limit is refused here, as the server refuses it when the body is read: minimal API binding answers
        // the server's refusal with a bare 413 and not with the problem document of 08 §2.
        if (context.Request.ContentLength > limit)
        {
            await WriteAsync(context, HttpErrors.MalformedRequest).ConfigureAwait(false);
            return;
        }

        // A body without a declared length is refused by the server while it is read. Binding catches that refusal, so the stream notes it
        // and the bare 413 becomes the same problem document. Only such a body is read through it, or every body when the limit is our own:
        // then the stream counts the bytes and refuses past the limit as the server does.
        var original = context.Request.Body;
        var watched = new RefusalWatchingStream(original, ownLimit);
        await using (watched.ConfigureAwait(false))
        {
            if (ownLimit is not null || (context.Request.ContentLength is null && limit is not null))
            {
                context.Request.Body = watched;
            }

            try
            {
                await next(context).ConfigureAwait(false);
                if (watched.Refused && !context.Response.HasStarted)
                {
                    context.Response.Clear();
                    await WriteAsync(context, HttpErrors.MalformedRequest).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!context.Response.HasStarted
                && context.Features.Get<IHttpRequestTimeoutFeature>()?.RequestTimeoutToken.IsCancellationRequested == true)
            {
                // The limit cancelled the request, not the client: the client's own cancellation goes on to the exception handler, which
                // closes it with 499 and no error log (08 §2).
                context.Response.Clear();
                await WriteAsync(context, ApplicationErrors.RequestTimeout).ConfigureAwait(false);
            }
            finally
            {
                context.Request.Body = original;
            }
        }
    }

    private Task WriteAsync(HttpContext context, ErrorDescriptor error) =>
        TypedResults.Problem(mapper.Map([error.ToError()], context)).ExecuteAsync(context);

    // Passes reads through and notes the server's refusal of a body over the limit (413), which it lets go on as thrown. Given a limit of
    // its own, it counts the bytes and throws that refusal itself once more are read than the limit allows.
    private sealed class RefusalWatchingStream(Stream inner, long? limit) : Stream
    {
        private long _read;

        public bool Refused { get; private set; }

        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            try
            {
                return Count(inner.Read(buffer, offset, count));
            }
            catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                Refused = true;
                throw;
            }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                return Count(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));
            }
            catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                Refused = true;
                throw;
            }
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int Count(int read)
        {
            _read += read;
            return _read > limit
                ? throw new BadHttpRequestException("The request body is larger than the limit.", StatusCodes.Status413PayloadTooLarge)
                : read;
        }
    }
}
