using Microsoft.Extensions.Logging;

namespace SwiftRide.Messaging;

internal sealed class ServiceLogLoggerProvider(ServiceLogStore store) : ILoggerProvider
{
    private static readonly string[] DirectRecordedCategories =
    [
        "SwiftRide.Messaging.CorrelationLoggingMiddleware",
        "SwiftRide.Messaging.IntegrationEventPublishFilter",
        "SwiftRide.Messaging.IntegrationEventConsumeFilter"
    ];

    public ILogger CreateLogger(string categoryName) => new StoreLogger(store, categoryName);

    public void Dispose() { }

    private sealed class StoreLogger(ServiceLogStore store, string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel)
        {
            if (logLevel == LogLevel.None) return false;
            foreach (var prefix in DirectRecordedCategories)
            {
                if (categoryName.StartsWith(prefix, StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;

            var text = formatter(state, exception);
            if (string.IsNullOrWhiteSpace(text)) return;

            if (categoryName == "Microsoft.Hosting.Lifetime" &&
                text.StartsWith("Application started.", StringComparison.Ordinal))
            {
                store.Record("INFO", "Hệ thống", "Dịch vụ đã khởi động, sẵn sàng nhận kết nối");
                return;
            }

            if (categoryName.EndsWith("QuoteExpiryDispatcher", StringComparison.Ordinal) &&
                text.StartsWith("Quote expired.", StringComparison.Ordinal))
            {
                store.Record("INFO", "Worker", FormatWorkerLine(text, "Tự hủy báo giá quá hạn"));
                return;
            }

            if (categoryName.EndsWith("ProcessPaymentTimedOutConsumer", StringComparison.Ordinal) &&
                text.StartsWith("Ignoring stale payment timeout", StringComparison.Ordinal))
            {
                store.Record("INFO", "MQ Nhận", ServiceLogFormatting.ShortenGuids("Bỏ qua timeout cũ (đã có kết quả): " + text));
                return;
            }

            // Skip noisy framework/EF Info logs; keep all warnings/errors and application domain logs.
            var isFrameworkNoise =
                categoryName.StartsWith("Microsoft.", StringComparison.Ordinal) ||
                categoryName.StartsWith("System.", StringComparison.Ordinal) ||
                categoryName.StartsWith("MassTransit", StringComparison.Ordinal);

            if (isFrameworkNoise && logLevel < LogLevel.Warning)
                return;

            var level = logLevel >= LogLevel.Error ? "ERROR" : logLevel >= LogLevel.Warning ? "WARN" : "INFO";
            var source = categoryName.Contains("Outbox") || categoryName.Contains("Worker") || categoryName.Contains("Reconciler") || categoryName.Contains("Scheduler")
                ? "Worker"
                : categoryName.StartsWith("MassTransit", StringComparison.Ordinal)
                    ? "RabbitMQ"
                    : "Hệ thống";

            var firstLine = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? text;
            if (exception is not null && !firstLine.Contains(exception.Message, StringComparison.Ordinal))
                firstLine = $"{firstLine}: {exception.Message}";

            store.Record(level, source, ServiceLogFormatting.ShortenGuids(firstLine));
        }

        private static string FormatWorkerLine(string raw, string prefix)
        {
            var marker = "Diễn giải: ";
            var idx = raw.IndexOf(marker, StringComparison.Ordinal);
            var clean = idx >= 0 ? raw[(idx + marker.Length)..].Trim() : $"{prefix}: {raw}";
            return ServiceLogFormatting.ShortenGuids(clean);
        }
    }
}
