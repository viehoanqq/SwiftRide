# Tóm gọn `src/BuildingBlocks` — SwiftRide

> **Nói ngắn gọn:** `BuildingBlocks` là phần **dùng chung giữa các microservice**, được tách làm đúng **2 project** để không bị "dính" phụ thuộc hạ tầng vào tầng nghiệp vụ:
> 1. **`SwiftRide.Contracts`** = Hợp đồng dữ liệu thuần C# (**0 NuGet**).
> 2. **`SwiftRide.Messaging`** = Hạ tầng truyền thông RabbitMQ, JWT, Correlation Log & `.env`.

---

## 1. Kiến trúc phụ thuộc (Tại sao tách làm 2 project?)

```text
  *.Domain           ──► (Không tham chiếu BuildingBlocks — lõi thuần 100%)
  *.Application      ──► SwiftRide.Contracts     (Chỉ biết DTO, Enum, IIntegrationEvent, QueueNames)
  *.Infrastructure   ──► SwiftRide.Messaging     ──► SwiftRide.Contracts
  *.Api (qua Infra)  ──► dùng JwtAuthenticationExtensions, CorrelationLoggingMiddleware, MapSwiftRideLogs, DotEnvLoader
  ApiGateway         ──► Link trực tiếp file DotEnvLoader.cs (không kéo MassTransit/JWT vào Gateway)
```

- **Ý nghĩa Clean Architecture (ISP + DIP):** Nếu gộp chung `Contracts` và `Messaging`, khi tầng `TripService.Application` tạo sự kiện `ProcessPayment` sẽ bị kéo theo cả `MassTransit.RabbitMQ` và `Microsoft.AspNetCore.App`. Tách đôi giúp `*.Application` sạch hoàn toàn thư viện hạ tầng, còn các service **không bao giờ phải reference chéo nhau**.

---

## 2. Project 1: `SwiftRide.Contracts` (Hợp đồng giao tiếp thuần)

> File project: [SwiftRide.Contracts.csproj](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/SwiftRide.Contracts.csproj) — **0 gói NuGet ngoài**, chỉ gồm 2 thư mục:

### 2.1 `Events/` — 18 sự kiện tích hợp & 18 hàng đợi RabbitMQ
| File | Chứa gì? |
|---|---|
| [EventMetadata.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/EventMetadata.cs) | Interface `IIntegrationEvent` (`EventId`, `CorrelationId`, `CausationId`, `OccurredAt`, `SchemaVersion = 1`) chuẩn hóa truy vết nhân quả & chống xử lý trùng. |
| [QueueNames.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/QueueNames.cs) | 18 hằng số tên queue bền vững (`matching.*`, `trip.*`, `payment.*`). |
| [UserRegistered.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/UserRegistered.cs) | Event `UserRegistered` + hằng số `WalletRegistrationProtocol` (`subject: identity-service`, `scope: wallets:register`). |
| [DriverRegistered.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/DriverRegistered.cs) | Event `DriverRegistered` gửi sang `MatchingService`. |
| [QuoteEvents.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/QuoteEvents.cs) | `QuoteRequested` (có tùy chọn `PromoCode`), `QuoteCalculated`, `QuoteFailed`. |
| [MatchEvents.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/MatchEvents.cs) | `MatchRequested`, `DriverMatched`, `MatchFailed`. |
| [TripAndPaymentEvents.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/TripAndPaymentEvents.cs) | `TripAccepted`, `RideCompleted`, `PaymentSettled`, `PaymentFailed`, `TripClosed`. |
| [PaymentSagaEvents.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/PaymentSagaEvents.cs) | 5 thông điệp Saga (`ProcessPayment`, `ProcessPaymentTimedOut`, `RefundPayment`, `PaymentRefunded`, `PaymentRefundFailed`) + `SagaRefundReasonCodes` / `SagaRefundFailureCodes`. |

### 2.2 `Payments/` — Hợp đồng thanh toán & ví
| File | Chứa gì? |
|---|---|
| [PaymentContracts.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Payments/PaymentContracts.cs) | Enum serialize chữ in hoa (`PaymentMethod`: `WALLET/CARD`, `PaymentState`: `PENDING/SUCCEEDED/FAILED/REFUNDED`, `LedgerEntryType`: `CHARGE/REFUND`), DTOs thanh toán/hoàn tiền, `PaymentProtocol` (key chống trùng `trip:{id}:payment:v1`, `trip:{id}:refund:v1`, Service subject/scope/policy) và `PaymentErrorCodes`. |
| [WalletBalanceResponse.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Payments/WalletBalanceResponse.cs) | DTO đọc nhanh số dư ví Rider (`RiderId`, `Balance`) dùng cho `GET /internal/wallets/{riderId}/balance`. |

---

## 3. Project 2: `SwiftRide.Messaging` (Hạ tầng dùng chung)

> File project: [SwiftRide.Messaging.csproj](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/SwiftRide.Messaging.csproj) — tham chiếu `SwiftRide.Contracts`, `MassTransit.RabbitMQ` và `Microsoft.AspNetCore.Authentication.JwtBearer`. Gom gọn vào **4 nhóm nhiệm vụ**:

### Nhóm 1 — Cấu hình RabbitMQ / MassTransit (`Testing` tự chuyển sang In-Memory)
- [MessagingExtensions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/MessagingExtensions.cs) (`AddSwiftRideMessaging`):
  - Tự tạo queue `Durable = true`, `PrefetchCount = 16`, bật `PublisherConfirmation = true`.
  - Gắn **Bounded Exponential Retry**: thử lại tối đa `3` lần (`1000ms` → `10000ms`, bước `2000ms`); nhưng **bỏ qua retry và đẩy thẳng sang `*_error`** nếu gặp lỗi dữ liệu (`JsonException`, `ArgumentException`, `FormatException`).
  - Khi môi trường là `Testing`: tự động đổi sang `UsingInMemory(...)` để chạy unit/API test trên RAM không cần RabbitMQ thật.
- [RabbitMqOptions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/RabbitMqOptions.cs): lớp options ánh xạ section `RabbitMQ` (kèm `ValidateOnStart`).

### Nhóm 2 — Xác thực JWT Bearer tập trung cho 4 service
- [JwtAuthenticationExtensions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/JwtAuthenticationExtensions.cs) (`AddSwiftRideJwtAuthentication`):
  - Giữ nguyên tên claim gốc (`MapInboundClaims = false`), khóa `HmacSha256`, `ClockSkew = 30s`, bắt buộc `Jwt:Key >= 32 bytes` lúc khởi động (`ValidateOnStart`).
  - Chuẩn hóa JSON trả về khi `401` (`TOKEN_EXPIRED` / `TOKEN_INVALID` / `UNAUTHORIZED`) và `403` (`FORBIDDEN`), thay vì trả body rỗng mặc định của ASP.NET Core.

### Nhóm 3 — Truy vết phân tán (`CorrelationId`) & Nhật ký sống (`/logs`)
- [CorrelationLoggingMiddleware.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/CorrelationLoggingMiddleware.cs): nhận hoặc tự tạo header `X-Correlation-Id` cho mọi HTTP request và ghi log kết quả.
- [IntegrationEventPublishFilter.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/IntegrationEventPublishFilter.cs) & [IntegrationEventConsumeFilter.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/IntegrationEventConsumeFilter.cs): chặn ở pipeline phát/nhận MassTransit để gắn `MessageId`, `CorrelationId`, `CausationId`, `RetryAttempt` vào log.
- [IntegrationEventDescriptions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/IntegrationEventDescriptions.cs) & [IntegrationEventLogFields.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/IntegrationEventLogFields.cs): dịch 18 event thành mô tả tiếng Việt ngắn gọn và trích xuất trường log (`TripId`, `UserId`, `Queue`).
- [ServiceLogStore.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/ServiceLogStore.cs): bộ đệm vòng trên RAM giữ tối đa **60 dòng log mới nhất** mỗi service; tự động **lọc bỏ các `GET` polling nhiễu** (`/trips/*`, `/auth/me`, `/wallets/*`, `/payments/*`, `/availability/me`) nhưng vẫn giữ `PUT /admin/*`, `GET /internal/wallets/*/balance`, các lệnh `POST` và lỗi `5xx`.
- [ServiceLogLoggerProvider.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/ServiceLogLoggerProvider.cs): gom log khởi động/worker/cảnh báo vào `ServiceLogStore` (bỏ qua log info nhiễu của EF Core/Microsoft/MassTransit).
- [ServiceLogEndpointExtensions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/ServiceLogEndpointExtensions.cs) (`MapSwiftRideLogs`): mở 2 endpoint `GET /logs` và `POST /logs/clear` trên từng service để `ApiGateway` gom về UI.

### Nhóm 4 — Đọc cấu hình `.env`
- [DotEnvLoader.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/DotEnvLoader.cs): đi ngược từ thư mục chạy hiện tại lên gốc solution tìm file `.env`, nạp vào biến môi trường nhưng **không ghi đè** biến OS/Docker có sẵn.

---

## 4. Câu trả lời nhanh nếu bị hỏi khi bảo vệ

1. **Hỏi: `BuildingBlocks` có phải một microservice chạy riêng không?**
   - **Đáp:** Không. Đây là 2 **class library** biên dịch nhúng vào các service (`Contracts` + `Messaging`), không có port riêng.
2. **Hỏi: Vì sao phải tách `Contracts` và `Messaging`?**
   - **Đáp:** Để tầng `Application` của các service chỉ phụ thuộc `SwiftRide.Contracts` (thuần C#, 0 NuGet), giữ đúng **Dependency Rule** của Clean Architecture mà không bị dính `MassTransit` hay `JwtBearer`.
3. **Hỏi: Khi chạy `dotnet test` không bật RabbitMQ thì `AddSwiftRideMessaging` xử lý sao?**
   - **Đáp:** Kiểm tra `Environment == "Testing"` → tự động dùng `bus.UsingInMemory(...)`, nhờ vậy 123 test vẫn chạy nhanh hoàn toàn trên RAM.
