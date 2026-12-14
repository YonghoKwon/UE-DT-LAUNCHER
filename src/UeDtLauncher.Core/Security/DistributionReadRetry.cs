using System.Net;

namespace UeDtLauncher;

internal sealed class DistributionReadRetry(Action<int>? report = null, TimeProvider? timeProvider = null)
{
    internal const int MaxAttempts = 6;
    internal static readonly TimeSpan RequestWaitBudget = TimeSpan.FromSeconds(180);
    internal static readonly HttpRequestOptionsKey<long> WaitGeneration = new("DistributionReadWaitGeneration");
    internal static readonly HttpRequestOptionsKey<TransferBudget> PayloadBudget = new("DistributionReadPayloadBudget");
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private readonly object gate = new();
    private readonly Dictionary<string, Window> windows = new(StringComparer.Ordinal);
    private TimeSpan noProgressLimit = TimeSpan.FromSeconds(600);
    internal Action<int>? ReportWait { get; set; } = report;

    private sealed class Window
    {
        internal long Generation;
        internal TimeSpan Until;
        internal TimeSpan WaitSinceProgress;
    }

    internal sealed class TransferBudget
    {
        private int attempts;
        internal bool HasAttempt => attempts < MaxAttempts;
        internal TimeSpan RemainingWait { get; set; } = RequestWaitBudget;
        internal void StartAttempt() => attempts++;
    }

    internal void SetFileCount(int count)
    {
        lock (gate) noProgressLimit = TimeSpan.FromSeconds(Math.Max(600, ((count + 7999L) / 8000) * 90));
    }

    internal void FileCompleted()
    {
        lock (gate)
            foreach (var window in windows.Values)
            {
                var remaining = Remaining(window.Until);
                window.WaitSinceProgress = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
            }
    }

    internal async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send, CancellationToken token)
    {
        var origin = RequestSignatures.Origin(request.RequestUri!);
        Window window;
        lock (gate)
        {
            if (!windows.TryGetValue(origin, out window!)) windows.Add(origin, window = new());
        }

        request.Options.TryGetValue(PayloadBudget, out var payload);
        var remainingBudget = payload?.RemainingWait ?? RequestWaitBudget;
        for (var retry = 0; ; retry++)
        {
            long generation;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                TimeSpan wait;
                lock (gate)
                {
                    generation = window.Generation;
                    wait = Remaining(window.Until);
                }
                if (wait <= TimeSpan.Zero) break;
                if (wait > remainingBudget) throw Exhausted(Seconds(wait));
                var started = clock.GetTimestamp();
                await Task.Delay(wait, clock, token);
                remainingBudget -= clock.GetElapsedTime(started);
                if (payload is not null) payload.RemainingWait = remainingBudget;
            }

            using var outgoing = new HttpRequestMessage(request.Method, request.RequestUri)
            {
                Version = request.Version,
                VersionPolicy = request.VersionPolicy
            };
            foreach (var header in request.Headers) outgoing.Headers.TryAddWithoutValidation(header.Key, header.Value);
            foreach (var option in request.Options) outgoing.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
            outgoing.Options.Set(WaitGeneration, generation);

            TimeSpan delay;
            try
            {
                payload?.StartAttempt();
                var response = await send(outgoing, token);
                if (response.StatusCode != HttpStatusCode.TooManyRequests) return response;
                using (response) delay = ReadDelay(response, clock.GetUtcNow()) ?? Fallback(retry);
            }
            catch (ChallengeRateLimitedException error)
            {
                delay = error.Delay ?? Fallback(retry);
            }

            token.ThrowIfCancellationRequested();
            if (retry + 1 >= MaxAttempts || payload?.HasAttempt == false || delay > remainingBudget)
                throw Exhausted(Seconds(delay));
            int announce;
            lock (gate)
            {
                var now = Now();
                // An in-flight response from a completed pause cannot start a new pause.
                if (generation != window.Generation && window.Until <= now) continue;
                var active = window.Until > now;
                var until = now + delay;
                if (until <= window.Until) continue;
                var extension = until - (active ? window.Until : now);
                if (window.WaitSinceProgress + extension > noProgressLimit) throw Exhausted(Seconds(delay));
                var previousSeconds = active ? Seconds(window.Until - now) : 0;
                window.WaitSinceProgress += extension;
                if (!active) window.Generation++;
                window.Until = until;
                var seconds = Seconds(delay);
                announce = seconds > previousSeconds ? seconds : 0;
            }
            if (announce > 0) ReportWait?.Invoke(announce);
        }
    }

    private TimeSpan Now() => TimeSpan.FromSeconds(clock.GetTimestamp() / (double)clock.TimestampFrequency);
    private TimeSpan Remaining(TimeSpan until) => until - Now();
    private static TimeSpan Fallback(int retry) => TimeSpan.FromSeconds(1 << Math.Min(retry, 4));
    private static int Seconds(TimeSpan duration) => (int)Math.Clamp(Math.Ceiling(duration.TotalSeconds), 0, 86400);
    private const string WaitPrefix = "서버 요청 한도에 도달했습니다. 약 ";
    private const string WaitSuffix = "초 뒤 자동으로 다시 확인합니다.";
    internal static string WaitMessage(int seconds) => $"{WaitPrefix}{seconds}{WaitSuffix}";
    internal static LauncherProgress WaitProgress(int seconds) =>
        new("RateLimitWait", WaitMessage(seconds), RetryAfterSeconds: seconds);
    internal static int? LegacyWaitSeconds(string? message)
    {
        if (message is null || !message.StartsWith(WaitPrefix, StringComparison.Ordinal) ||
            !message.EndsWith(WaitSuffix, StringComparison.Ordinal))
            return null;
        return int.TryParse(message.AsSpan(WaitPrefix.Length, message.Length - WaitPrefix.Length - WaitSuffix.Length), out var seconds) &&
            seconds is >= 0 and <= 86400 && message == WaitMessage(seconds) ? seconds : null;
    }
    private static HttpStatusFailureException Exhausted(int seconds) =>
        new("rate-limited", HttpStatusCode.TooManyRequests, seconds);

    internal static TimeSpan? ReadDelay(HttpResponseMessage response, DateTimeOffset utcNow)
    {
        var header = response.Headers.RetryAfter;
        var delay = header?.Delta ?? (header?.Date is { } date ? date - utcNow : (TimeSpan?)null);
        if (delay is { } value) return value < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : value;
        return response.Headers.TryGetValues("X-UE-DT-Auth-Error", out var values) && values.Contains("auth-capacity")
            ? TimeSpan.FromSeconds(60) : null;
    }
}

internal sealed class ChallengeRateLimitedException(TimeSpan? delay) : Exception
{
    internal TimeSpan? Delay { get; } = delay;
}

internal sealed class DistributionReadRetryHandler(DistributionReadRetry policy, HttpMessageHandler inner)
    : DelegatingHandler(inner)
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
        request.Content is null && (request.Method == HttpMethod.Get || request.Method == HttpMethod.Head)
            ? policy.SendAsync(request, base.SendAsync, token)
            : base.SendAsync(request, token);
}

internal sealed class DistributionRequestTimeout(TimeSpan timeout, HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        attempt.CancelAfter(timeout);
        try { return await base.SendAsync(request, attempt.Token); }
        catch (OperationCanceledException error) when (attempt.IsCancellationRequested && !token.IsCancellationRequested)
        {
            throw new DistributionResponseHeadersTimeoutException(error);
        }
    }
}

internal sealed class DistributionResponseHeadersTimeoutException(OperationCanceledException inner)
    : OperationCanceledException("The distribution response headers did not arrive before the request deadline.",
        inner, inner.CancellationToken);
