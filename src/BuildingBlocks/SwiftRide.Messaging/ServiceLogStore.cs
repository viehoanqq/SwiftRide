using System.Text.RegularExpressions;

namespace SwiftRide.Messaging;

public sealed record ServiceLogEntry(
    long Id,
    DateTime TimestampUtc,
    string Level,
    string Source,
    string Message,
    string? CorrelationId = null);

public sealed record ServiceLogSnapshot(
    string Service,
    string DisplayName,
    string Status,
    IReadOnlyList<ServiceLogEntry> Logs);

public sealed class ServiceLogStore
{
    private const int Capacity = 60;
    private readonly Lock _sync = new();
    private readonly Queue<ServiceLogEntry> _entries = new();
    private long _nextId;

    public void Record(string level, string source, string message, string? correlationId = null)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        var entry = new ServiceLogEntry(
            Interlocked.Increment(ref _nextId),
            DateTime.UtcNow,
            level,
            source,
            TrimMessage(message),
            string.IsNullOrWhiteSpace(correlationId) ? null : correlationId);

        lock (_sync)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > Capacity)
                _entries.Dequeue();
        }
    }

    public IReadOnlyList<ServiceLogEntry> GetRecent(int limit = 5)
    {
        var take = Math.Clamp(limit, 1, 20);
        lock (_sync)
        {
            return _entries.Reverse().Take(take).ToArray();
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
        }
    }

    private static string TrimMessage(string value)
    {
        var firstLine = value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? "";
        return firstLine.Length <= 180 ? firstLine : firstLine[..177] + "...";
    }
}

internal static partial class ServiceLogFormatting
{
    public static string ShortGuid(Guid? id) =>
        id is Guid value && value != Guid.Empty ? value.ToString("D")[..8] : "-";

    public static string ShortenGuids(string text) =>
        GuidRegex().Replace(text, m => m.Value[..8]);

    public static bool ShouldRecordHttp(string method, string? path, int statusCode)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        var p = path.ToLowerInvariant();
        if (p.StartsWith("/logs") || p.StartsWith("/health") || p.StartsWith("/swagger") || p == "/favicon.ico")
            return statusCode >= 500;

        if (statusCode >= 500) return true;

        // Ignore high-frequency UI/Postman polling GET endpoints so real actions remain visible.
        if (HttpMethodsEqual(method, "GET"))
        {
            if (p.StartsWith("/internal/wallets/") && p.EndsWith("/balance")) return true;
            if (p.StartsWith("/admin/")) return true;
            if (p == "/auth/me" ||
                p.StartsWith("/trips") ||
                p.StartsWith("/drivers/me") ||
                p.StartsWith("/availability/me") ||
                p.StartsWith("/wallets") ||
                p.StartsWith("/payments"))
            {
                return false;
            }
        }

        return true;
    }

    public static string FormatHttp(string method, string? path, int statusCode, string? errorCode = null)
    {
        var normalized = (path ?? "/").TrimEnd('/');
        if (normalized.Length == 0) normalized = "/";
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var m = method.ToUpperInvariant();

        string summary;
        if (m == "POST" && segments is ["auth", "register"])
            summary = "Đăng ký tài khoản";
        else if (m == "POST" && segments is ["auth", "login"])
            summary = "Đăng nhập";
        else if (m == "POST" && segments is ["trips"])
            summary = "Rider tạo chuyến mới";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "trips" && segments[2] == "confirm")
            summary = $"Rider xác nhận chuyến ({ShortSegmentId(segments[1])})";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "trips" && segments[2] == "cancel")
            summary = $"Rider hủy chuyến ({ShortSegmentId(segments[1])})";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "trips" && segments[2] == "driver-accept")
            summary = $"Tài xế nhận chuyến ({ShortSegmentId(segments[1])})";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "trips" && segments[2] == "driver-reject")
            summary = $"Tài xế từ chối lời mời ({ShortSegmentId(segments[1])})";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "trips" && segments[2] == "en-route")
            summary = $"Tài xế đang đến đón ({ShortSegmentId(segments[1])})";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "trips" && segments[2] == "pickup")
            summary = $"Tài xế đã đón khách ({ShortSegmentId(segments[1])})";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "trips" && segments[2] == "dropoff")
            summary = $"Tài xế trả khách, mở Payment Saga ({ShortSegmentId(segments[1])})";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "trips" && segments[2] == "refund-approval")
            summary = $"Admin duyệt hoàn tiền ({ShortSegmentId(segments[1])})";
        else if (m == "POST" && segments is ["availability", "online"])
            summary = "Tài xế bật nhận chuyến (Available)";
        else if (m == "POST" && segments is ["availability", "offline"])
            summary = "Tài xế tắt nhận chuyến (Offline)";
        else if (m == "GET" && segments.Length == 4 && segments[0] == "internal" && segments[1] == "wallets" && segments[3] == "balance")
            summary = $"Kiểm tra số dư ví ({ShortSegmentId(segments[2])})";
        else if (m == "PUT" && segments.Length == 4 && segments[0] == "admin" && segments[1] == "wallets" && segments[3] == "balance")
            summary = $"Admin đặt lại số dư ví ({ShortSegmentId(segments[2])})";
        else if (m == "POST" && segments is ["payments"])
            summary = "Thanh toán nội bộ";
        else if (m == "POST" && segments.Length == 3 && segments[0] == "payments" && segments[2] == "refund")
            summary = $"Hoàn tiền nội bộ ({ShortSegmentId(segments[1])})";
        else
            summary = $"{m} {ShortenGuids(normalized)}";

        var errorTag = string.IsNullOrWhiteSpace(errorCode) ? "" : $" ({errorCode})";
        return $"{summary} -> HTTP {statusCode}{errorTag}";
    }

    private static string ShortSegmentId(string value) =>
        Guid.TryParse(value, out var g) ? g.ToString("D")[..8] : value;

    private static bool HttpMethodsEqual(string method, string expected) =>
        string.Equals(method, expected, StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex GuidRegex();
}
