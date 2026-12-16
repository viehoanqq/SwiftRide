# Luồng Ghi Log Hệ Thống SwiftRide (Từ Khởi Tạo Tới Frontend `/log`)

> Tài liệu mô tả chính xác đường đi của log trong codebase hiện tại: **bắt đầu đăng ký ở đâu → đi qua lớp nào → lọc cái gì → cuối cùng xuất ra đâu**.

---

## 1. Sơ đồ tổng quan luồng ghi log

```text
  [1. HTTP Request]                  [2. RabbitMQ / MassTransit]            [3. Worker / System]
  Client -> Gateway -> Service       Outbox -> Publish / Consume            QuoteExpiry, Outbox, Startup
            │                                    │                                    │
            ▼                                    ▼                                    ▼
  CorrelationLoggingMiddleware       IntegrationEventPublishFilter          ServiceLogLoggerProvider
  (gắn X-Correlation-Id)             IntegrationEventConsumeFilter          (lọc log nhiễu EF/Framework)
            │                                    │                                    │
            ├──────────────────┬─────────────────┴────────────────────────────────────┘
            │                  │
            ▼                  ▼
   [Đầu ra 1: Console]   [Đầu ra 2: RAM Ring Buffer]
   ILogger -> Terminal    ServiceLogStore (giữ tối đa 60 dòng/service)
   (đủ EventId,           │
    CorrelationId,        ▼
    CausationId,         MapSwiftRideLogs: GET /logs & POST /logs/clear (trên 4 service)
    TraceId,              │
    Diễn giải...)         ▼
                         ApiGateway LogsController (GET /logs gọi song song 4 service, timeout 3s)
                          │
                          ▼
                         Frontend LogPage.jsx (/log - tự động polling mỗi 3 giây)
```

---

## 2. Điểm bắt đầu (Lúc 4 Microservice khởi động)

Mọi việc ghi log được kích hoạt ở **2 điểm** ngay khi ứng dụng .NET khởi chạy:

### 2.1 Đăng ký hạ tầng Log & RabbitMQ Filters (`*.Infrastructure/DependencyInjection.cs`)
Cả 4 service (`Identity`, `Matching`, `Trip`, `Payment`) đều gọi `services.AddSwiftRideMessaging(...)` tại [MessagingExtensions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/MessagingExtensions.cs#L21-L96):
1. `TryAddSingleton<ServiceLogStore>()`: tạo 1 bộ đệm trên RAM cho mỗi service (sức chứa `60` dòng mới nhất).
2. `TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, ServiceLogLoggerProvider>())`: cắm thêm một Logger Provider tùy biến để thu thập log từ Background Worker và hệ thống.
3. Gắn `UsePublishFilter(typeof(IntegrationEventPublishFilter<>), context)` và `UseConsumeFilter(typeof(IntegrationEventConsumeFilter<>), context)` vào MassTransit (riêng `ConsumeFilter` được đặt **bên trong** `UseMessageRetry` để mỗi lần retry đều ghi log riêng).

### 2.2 Gắn Middleware & Mở endpoint `/logs` (`*.Api/Program.cs`)
Ở 4 file `Program.cs` ([Identity](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Api/Program.cs#L40-L69), [Matching](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Api/Program.cs#L54-L67), [Trip](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Api/Program.cs#L46-L62), [Payment](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Api/Program.cs#L50-L67)):
1. Đầu pipeline HTTP: `app.UseMiddleware<CorrelationLoggingMiddleware>()` — **đứng trước** `ExceptionMiddleware`, `UseAuthentication`, `UseAuthorization`, `MapControllers`.
2. Cuối pipeline: `ServiceLogEndpointExtensions.MapSwiftRideLogs(app, serviceName, displayName)` mở sẵn `GET /logs` và `POST /logs/clear` (`.AllowAnonymous()`) trên từng service.

---

## 3. Log đi qua 3 con đường chi tiết

### Con đường A — HTTP Request (Qua Middleware)
File xử lý: [CorrelationLoggingMiddleware.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/CorrelationLoggingMiddleware.cs#L11-L51)

1. **Vào middleware:**
   - Đọc header `X-Correlation-Id` từ request (nếu không có hoặc không phải GUID hợp lệ thì tự sinh `Guid.NewGuid()`).
   - Ghi lại `X-Correlation-Id` vào **Response Header** để client lần theo khi cần.
   - Mở `logger.BeginScope(...)` gắn `RequestCorrelationId`, `TraceId`, `HttpMethod`, `HttpPath`.
2. **Chạy vào Controller / Nghiệp vụ (`await next(context)`):**
   - Nếu Controller/AppService ném lỗi nghiệp vụ (400, 409...), `ExceptionMiddleware` (vd [Trip ExceptionMiddleware.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Api/Middleware/ExceptionMiddleware.cs#L15-L26)) bắt lại, set `StatusCode` và lưu mã lỗi vào `context.Items["SwiftRideErrorCode"]`.
   - *Vì `CorrelationLoggingMiddleware` bọc bên ngoài `ExceptionMiddleware`, nên khi luồng quay ngược ra ngoài nó vẫn đọc được cả `StatusCode` cuối cùng lẫn `SwiftRideErrorCode`!*
3. **Khi request xử lý xong (quay ra):**
   - **Ghi ra Console:** gọi `logger.LogInformation("HTTP request completed... Diễn giải: Yêu cầu {Method} {Path} đã hoàn tất với mã HTTP {StatusCode}...")`.
   - **Lọc để ghi vào RAM `ServiceLogStore`:** kiểm tra qua `ServiceLogFormatting.ShouldRecordHttp(method, path, statusCode)` ([ServiceLogStore.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/ServiceLogStore.cs#L78-L105)):
     - **Bỏ qua** nếu `statusCode < 500` và là `GET` polling nhiễu: `/logs`, `/health`, `/swagger`, `/auth/me`, `/trips*`, `/drivers/me*`, `/availability/me`, `/wallets*`, `/payments*`.
     - **Giữ lại** mọi `POST`, `PUT`, `DELETE`, mọi `GET /internal/wallets/*/balance`, `GET /admin/*` và mọi lỗi `>= 500`.
     - Dùng `ServiceLogFormatting.FormatHttp(...)` dịch sang câu tiếng Việt ngắn (vd: `"Rider tạo chuyến mới -> HTTP 202"`, `"Tài xế trả khách, mở Payment Saga (3a1f...) -> HTTP 200"`), rồi gọi `logStore.Record(level, "HTTP", summary, requestId)`.
4. **Nếu có Exception chưa bắt được thoát ra (`catch`):**
   - Ghi `logger.LogWarning(...)` ra Console **và** đẩy mức `"ERROR"` vào `ServiceLogStore` rồi `throw` tiếp.

---

### Con đường B — RabbitMQ Publish & Consume (Qua MassTransit Filters)
1. **Chiều phát (`OutboxPublisher` $\rightarrow$ RabbitMQ):** [IntegrationEventPublishFilter.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/IntegrationEventPublishFilter.cs#L12-L54)
   - Chỉ xử lý message implement `IIntegrationEvent` (và bỏ qua kiểu cha `IIntegrationEvent` của MassTransit topology để không bị ghi 2 lần).
   - Gán `context.MessageId = message.EventId` và `context.CorrelationId = message.CorrelationId`.
   - Gọi `IntegrationEventDescriptions` + `IntegrationEventLogFields` để lấy `TripId`/`UserId`/`Queue` và câu diễn giải tiếng Việt.
   - Sau khi `await next.Send(context)` đẩy sang RabbitMQ thành công:
     - Ghi **Console**: `EventId`, `MessageId`, `CorrelationId`, `CausationId`, `TripId`, `UserId`, `Queue` + dòng `Diễn giải:`.
     - Ghi **`ServiceLogStore`**: nguồn `"MQ Phát"`, mức `"INFO"` (vd: `"Phát ProcessPayment: lệnh Payment thu tiền (trip 3a1f...)"`).
   - Nếu lỗi gửi: ghi `"WARN"` rồi `throw` để Outbox giữ lease thử lại vòng sau.

2. **Chiều nhận (`RabbitMQ` $\rightarrow$ `Consumer`):** [IntegrationEventConsumeFilter.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/IntegrationEventConsumeFilter.cs#L12-L50)
   - Chạy **bên trong** `UseMessageRetry` nên mỗi lần thử lại (`RetryAttempt` = 0, 1, 2, 3) đều có log riêng.
   - Sau khi Consumer chạy xong `await next.Send(context)`:
     - Ghi **Console**: thêm `RetryAttempt` + `Outcome=Success` + `Diễn giải:`.
     - Ghi **`ServiceLogStore`**: nguồn `"MQ Nhận"`, mức `"INFO"`.
   - Nếu Consumer ném lỗi: ghi `"WARN"` kèm `"lỗi lần {attempt + 1}"` rồi `throw` lại để MassTransit retry theo cấu hình hàm mũ hoặc đẩy sang queue `*_error`.

---

### Con đường C — Background Workers & Hệ thống (`ServiceLogLoggerProvider`)
File xử lý: [ServiceLogLoggerProvider.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/ServiceLogLoggerProvider.cs#L18-L91)

Mọi lệnh `logger.LogInformation/Warning/Error` nằm ngoài 2 luồng trên đều đi qua đây để đưa vào `ServiceLogStore`:
- **Chặn trùng:** bỏ qua 3 category `CorrelationLoggingMiddleware`, `IntegrationEventPublishFilter`, `IntegrationEventConsumeFilter` (vì chúng đã gọi `logStore.Record` trực tiếp rồi).
- **Chuyển đổi dòng đặc biệt thành tiếng Việt gọn:**
  - `Microsoft.Hosting.Lifetime` (`"Application started."`) $\rightarrow$ `"Dịch vụ đã khởi động, sẵn sàng nhận kết nối"` (nguồn `"Hệ thống"`).
  - `QuoteExpiryDispatcher` (`"Quote expired."`) $\rightarrow$ rút gọn phần `Diễn giải:` (nguồn `"Worker"`).
  - `ProcessPaymentTimedOutConsumer` (`"Ignoring stale payment timeout"`) $\rightarrow$ `"Bỏ qua timeout cũ (đã có kết quả): ..."` (nguồn `"MQ Nhận"`).
- **Lọc nhiễu framework:** các log mức `< Warning` của `Microsoft.*`, `System.*`, `MassTransit*` bị bỏ qua; chỉ giữ log Worker hoặc các `Warning`/`Error` (rút gọn GUID thành 8 ký tự đầu qua `ShortenGuids`) rồi gọi `store.Record(level, source, ...)`.

---

## 4. Cuối cùng log đi ra đâu và hiển thị ra sao?

| Đầu ra | Cơ chế | Chi tiết hiển thị & giới hạn |
|---|---|---|
| **1. Console Terminal** | `ILogger` mặc định của ASP.NET Core | In toàn bộ ra cửa sổ PowerShell của từng service khi chạy [3-run-services.ps1](file:///e:/KienTrucPhanMem/SwiftRide/3-run-services.ps1). Có đầy đủ `EventId`, `CorrelationId`, `CausationId`, `TraceId`, `RetryAttempt`, stacktrace lỗi. |
| **2. Bộ đệm RAM nội bộ** | [ServiceLogStore.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/ServiceLogStore.cs#L19-L68) | Giữ tối đa **`Capacity = 60` dòng mới nhất** cho mỗi service (`Queue` thread-safe với `Lock`). Tin nhắn dài bị cắt gọn ở **180 ký tự** (`...`). |
| **3. Endpoint từng Service** | [ServiceLogEndpointExtensions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/ServiceLogEndpointExtensions.cs#L9-L28) | Mở `GET /logs?limit={1..20}` (lấy ngược mới nhất lên đầu, mặc định 5) và `POST /logs/clear` (`.AllowAnonymous()`). |
| **4. ApiGateway Tổng hợp** | [LogsController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/ApiGateway/Controllers/LogsController.cs#L25-L91) | Nhận `GET /logs` hoặc `POST /logs/clear` tại cổng `:5000`, gọi song song (`Task.WhenAll`, timeout `3s`) tới 4 service (`identity-service`, `trip-service`, `matching-service`, `payment-service`), gom thành 1 JSON trả về (nếu service nào tắt sẽ báo `"Unreachable"`). |
| **5. Giao diện Web (`/log`)** | [LogPage.jsx](file:///e:/KienTrucPhanMem/SwiftRide/frontend/src/pages/LogPage.jsx#L16-L70) & [logsApi.js](file:///e:/KienTrucPhanMem/SwiftRide/frontend/src/api/logsApi.js#L4-L7) | Tự động gọi `GET /logs` qua Gateway mỗi **3 giây** (`limit` chọn được `4`, `5`, hoặc `10` dòng/service), hoặc bấm **Xóa log hiện tại** để gọi `POST /logs/clear` xóa sạch bộ đệm của cả 4 service. |

---

## 5. Cách dùng nhanh khi bảo vệ đồ án / debug
- **Xem trực tiếp trên Web:** mở màn hình `/log` trên Frontend (`http://localhost:5173/log`) — thấy ngay hành động tạo chuyến, check ví, phát/nhận RabbitMQ (`MQ Phát`, `MQ Nhận`), Worker tự hủy báo giá và Admin duyệt hoàn tiền nhảy lên theo thời gian thực mà không bị trôi bởi request polling.
- **Truy vết sâu khi có lỗi phân tán:** copy `CorrelationId` (chính là `TripId` hoặc `UserId`) tìm trong cửa sổ terminal của 4 service, và lần theo `CausationId` để biết tin nhắn cha nào sinh ra bước lỗi hiện tại (hoặc kiểm tra queue `*_error` trên RabbitMQ Management `:15672`).
