using System.Net;
using System.Net.Http.Headers;
using Locara.Core;
using Xunit;

namespace Locara.Checks;

public sealed class ProviderResponseLimitTests
{
    private const int SuccessLimit = 8 * 1024 * 1024;
    private const int ErrorLimit = 16 * 1024;

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(true, 12)]
    [InlineData(false, 12)]
    [InlineData(true, SuccessLimit + 1)]
    public async Task OversizedSuccessStopsReading(bool models, int? advertisedLength)
    {
        using var stream = new GeneratedBody(SuccessLimit * 2);
        using var transport = new ResponseHandler(stream, HttpStatusCode.OK, advertisedLength);

        var failure = await Assert.ThrowsAsync<InvalidDataException>(() => Send(models, Options(transport)));

        Assert.Contains("8", failure.Message);
        Assert.Equal(advertisedLength > SuccessLimit ? 0 : SuccessLimit + 1, stream.BytesRead);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(12)]
    [InlineData(ErrorLimit + 1)]
    public async Task OversizedErrorPreservesStatusAndRetryAfter(int? advertisedLength)
    {
        using var stream = new GeneratedBody(SuccessLimit * 2, """{"error":{"code":"insufficient_quota"}}"""u8.ToArray());
        using var transport = new ResponseHandler(stream, HttpStatusCode.TooManyRequests, advertisedLength);

        var failure = await Assert.ThrowsAsync<ProviderHttpException>(() => Send(false, Options(transport)));

        Assert.Equal(ProviderErrorKind.RateLimited, failure.Kind);
        Assert.Equal(HttpStatusCode.TooManyRequests, failure.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(7), failure.RetryAfter);
        Assert.DoesNotContain("insufficient_quota", failure.Message);
        Assert.Equal(advertisedLength > ErrorLimit ? 0 : ErrorLimit + 1, stream.BytesRead);
        Assert.True(stream.Disposed);
    }

    [Fact]
    public async Task ModelsCanFillTheEntireSuccessfulResponseLimit()
    {
        using var stream = new GeneratedBody(SuccessLimit, """{"data":[{"id":"fixture-model"}]}"""u8.ToArray());
        using var transport = new ResponseHandler(stream, HttpStatusCode.OK, null);

        Assert.Equal("fixture-model", Assert.Single(await ApiProvider.ListModels(Options(transport), default)));
        Assert.Equal(SuccessLimit, stream.BytesRead);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task TimeoutCancelsPendingBodyRead(HttpStatusCode status)
    {
        using var stream = new GeneratedBody(0, stall: true);
        using var transport = new ResponseHandler(stream, status, null);

        await Assert.ThrowsAsync<TimeoutException>(() => Send(true,
            Options(transport) with { TimeoutOverride = TimeSpan.FromSeconds(1) }));

        Assert.True(stream.Started.Task.IsCompletedSuccessfully);
        Assert.True(stream.Disposed);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task CallerCancellationCancelsPendingBodyRead(HttpStatusCode status)
    {
        using var cancellation = new CancellationTokenSource();
        using var stream = new GeneratedBody(0, stall: true);
        using var transport = new ResponseHandler(stream, status, null);
        var request = Send(false, Options(transport), cancellation.Token);
        await stream.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() => request);

        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(stream.Disposed);
    }

    private static ProviderOptions Options(HttpMessageHandler transport) =>
        new("openai-compatible", "fixture", "", "http://localhost:9000/v1") { Transport = transport };

    private static Task Send(bool models, ProviderOptions options, CancellationToken cancellation = default) =>
        models ? ApiProvider.ListModels(options, cancellation)
            : new ApiProvider(options).Translate([new Unit { Id = "row", Source = "Fixture" }],
                new Dictionary<string, string>(), cancellation);

    private sealed class ResponseHandler(Stream stream, HttpStatusCode status, int? advertisedLength) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(status) { Content = new StreamContent(stream) };
            response.Content.Headers.ContentLength = advertisedLength;
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return Task.FromResult(response);
        }
    }

    private sealed class GeneratedBody(int length, byte[]? prefix = null, bool stall = false) : Stream
    {
        public int BytesRead { get; private set; }
        public bool Disposed { get; private set; }
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            int read = Math.Min(buffer.Length, length - BytesRead);
            buffer[..read].Fill((byte)' ');
            if (prefix != null && BytesRead < prefix.Length)
                prefix.AsSpan(BytesRead, Math.Min(prefix.Length - BytesRead, read)).CopyTo(buffer);
            BytesRead += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            if (stall) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return Read(buffer.Span);
        }

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
