using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.Extensions.Options;
using YAF.Application.Errors;
using YAF.Core.Results;

namespace YAF.Http.Limits;

// 08 §6 rows Request body and Request timeout. It runs inside ASP.NET Core's request timeouts middleware, after routing, which has already
// applied an endpoint's own [RequestSizeLimit]; so it sets Http:MaxRequestBodyBytes only for an endpoint without one.
internal sealed class RequestLimitsMiddleware(RequestDelegate next, IOptions<HttpOptions> options, IProblemDetailsMapper mapper)
{
    private readonly long _maxRequestBodyBytes = options.Value.MaxRequestBodyBytes;

    public async Task InvokeAsync(HttpContext context)
    {
        var body = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (body is { IsReadOnly: false } && context.GetEndpoint()?.Metadata.GetMetadata<IRequestSizeLimitMetadata>() is null)
        {
            body.MaxRequestBodySize = _maxRequestBodyBytes;
        }

        // A declared length over the limit is refused here, as the server refuses it when the body is read: minimal API binding answers
        // the server's refusal with a bare 413 and not with the problem document of 08 §2.
        if (context.Request.ContentLength > body?.MaxRequestBodySize)
        {
            await WriteAsync(context, HttpErrors.MalformedRequest).ConfigureAwait(false);
            return;
        }

        // A body without a declared length is refused by the server while it is read. Binding catches that refusal, so the stream notes it
        // and the bare 413 becomes the same problem document. Only such a body is read through it.
        var original = context.Request.Body;
        var watched = new RefusalWatchingStream(original);
        await using (watched.ConfigureAwait(false))
        {
            if (context.Request.ContentLength is null && body?.MaxRequestBodySize is not null)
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

    // Passes reads through and notes the server's refusal of a body over the limit (413), which it lets go on as thrown.
    private sealed class RefusalWatchingStream(Stream inner) : Stream
    {
        public bool Refused { get; private set; }

        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Watch(() => inner.Read(buffer, offset, count));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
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

        private int Watch(Func<int> read)
        {
            try
            {
                return read();
            }
            catch (BadHttpRequestException exception) when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
            {
                Refused = true;
                throw;
            }
        }
    }
}
