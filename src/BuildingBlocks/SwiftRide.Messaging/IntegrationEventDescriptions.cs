using SwiftRide.Contracts.Events;

namespace SwiftRide.Messaging;

internal static class IntegrationEventDescriptions
{
    public static string Name(IIntegrationEvent message) => message switch
    {
        MatchRequested => "Trip yêu cầu Matching tìm tài xế",
        DriverMatched => "Matching đã tìm được tài xế; Trip tạo lời mời",
        MatchFailed => "Matching không tìm được tài xế; Trip kết thúc tìm xe",
        QuoteRequested => "Trip yêu cầu Matching tính giá chuyến đi",
        QuoteCalculated => "Matching đã tính giá; Trip cập nhật báo giá",
        QuoteFailed => "Matching từ chối báo giá; Trip đánh dấu thất bại",
        UserRegistered => "Người dùng đã đăng ký; Payment tạo ví",
        DriverRegistered => "Tài xế đã đăng ký; Matching tạo hồ sơ tài xế",
        TripAccepted => "Tài xế đã nhận chuyến; Matching đánh dấu bận",
        RideCompleted => "Chuyến đã trả khách; Payment bắt đầu thanh toán",
        PaymentSettled => "Thanh toán thành công; Trip đánh dấu đã thanh toán",
        PaymentFailed => "Thanh toán thất bại; Trip đánh dấu thanh toán thất bại",
        TripClosed => "Chuyến đã đóng; Matching giải phóng tài xế của chuyến",
        ProcessPayment => "Trip yêu cầu Payment thu tiền chuyến",
        ProcessPaymentTimedOut => "Đến hạn chờ thanh toán; Trip đối soát kết quả",
        RefundPayment => "Trip yêu cầu Payment hoàn khoản thu đã duyệt",
        PaymentRefunded => "Payment đã hoàn tiền; Trip cập nhật chuyến",
        PaymentRefundFailed => "Payment từ chối hoàn tiền; Trip cần hỗ trợ xử lý",
        _ => message.GetType().Name
    };

    public static string Subject(IIntegrationEvent message, Guid? tripId, Guid? userId) =>
        tripId is Guid trip ? $"chuyến {trip:D}" :
        userId is Guid user ? $"người dùng {user:D}" :
        $"luồng {message.CorrelationId:D}";

    public static string ShortSubject(Guid? tripId, Guid? userId, Guid correlationId) =>
        tripId is Guid trip ? $"trip {ServiceLogFormatting.ShortGuid(trip)}" :
        userId is Guid user ? $"user {ServiceLogFormatting.ShortGuid(user)}" :
        $"luồng {ServiceLogFormatting.ShortGuid(correlationId)}";

    public static string ShortAction(IIntegrationEvent message) => message switch
    {
        MatchRequested => "yêu cầu Matching tìm tài xế",
        DriverMatched => "đã khớp tài xế, tạo lời mời",
        MatchFailed => "không tìm được tài xế",
        QuoteRequested => "yêu cầu Matching tính giá",
        QuoteCalculated => "đã tính giá, cập nhật Quoted",
        QuoteFailed => "báo giá thất bại",
        UserRegistered => "yêu cầu Payment tạo ví",
        DriverRegistered => "yêu cầu Matching tạo hồ sơ",
        TripAccepted => "báo Matching khóa tài xế Busy",
        RideCompleted => "yêu cầu Payment thanh toán",
        PaymentSettled => "thanh toán thành công -> Paid",
        PaymentFailed => "thanh toán thất bại -> PaymentFailed",
        TripClosed => "đóng chuyến, giải phóng tài xế",
        ProcessPayment => "lệnh Payment thu tiền",
        ProcessPaymentTimedOut => "quá hạn chờ thanh toán -> đối soát",
        RefundPayment => "lệnh Payment hoàn tiền",
        PaymentRefunded => "hoàn tiền thành công -> Refunded",
        PaymentRefundFailed => "hoàn tiền từ chối -> cần xử lý",
        _ => message.GetType().Name
    };
}
