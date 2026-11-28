# TÀI LIỆU ÔN TẬP VẤN ĐÁP ĐỒ ÁN KIẾN TRÚC PHẦN MỀM — SWIFTRIDE (BACKEND)

> **Mục tiêu tài liệu:** Hệ thống hóa đầy đủ kiến thức từ **cơ bản → nâng cao** cho phần Backend đồ án **SwiftRide** (.NET 10 Microservices). Mỗi Service có **bộ câu hỏi ôn tập riêng** phủ đủ 5 khía cạnh: **(1) Lý thuyết Kiến trúc**, **(2) Code ở đâu & viết thế nào**, **(3) Luồng thực thi (Flow)**, **(4) Bảo mật**, **(5) Hiệu năng & Đồng thời + Design Patterns**.
> Mọi tên file, class, method, hằng số và cấu hình dưới đây đều đối chiếu trực tiếp từ mã nguồn hiện tại của dự án.

---

## Mục lục nhanh

1. [Bản đồ tổng quan toàn hệ thống (Cheat Sheet)](#bản-đồ-tổng-quan-toàn-hệ-thống-cheat-sheet)
2. [Bộ câu hỏi 1 — Kiến trúc Tổng thể, BuildingBlocks & ApiGateway (`:5000`)](#bộ-câu-hỏi-1--kiến-trúc-tổng-thể-buildingblocks--apigateway-5000)
3. [Bộ câu hỏi 2 — IdentityService (`:5004` — SQL Server `UserDb :1435`)](#bộ-câu-hỏi-2--identityservice-5004--sql-server-userdb-1435)
4. [Bộ câu hỏi 3 — MatchingService (`:5002` — MongoDB `MatchDb :27018`)](#bộ-câu-hỏi-3--matchingservice-5002--mongodb-matchdb-27018)
5. [Bộ câu hỏi 4 — TripService (`:5001` — SQL Server `TripDb :1434`)](#bộ-câu-hỏi-4--tripservice-5001--sql-server-tripdb-1434)
6. [Bộ câu hỏi 5 — PaymentService (`:5003` — PostgreSQL `PayDb :5433`)](#bộ-câu-hỏi-5--paymentservice-5003--postgresql-paydb-5433)
7. [Bộ câu hỏi 6 — Câu hỏi Tổng hợp Nâng cao, Tình huống Sự cố & Trade-offs](#bộ-câu-hỏi-6--câu-hỏi-tổng-hợp-nâng-cao-tình-huống-sự-cố--trade-offs)

---

## Bản đồ tổng quan toàn hệ thống (Cheat Sheet)

### 1. Sơ đồ giao tiếp tổng quan

```text
React Frontend (:5173)
        │  (HTTP/REST + Bearer User JWT + X-Correlation-ID)
        ▼
ApiGateway (:5000) — YARP Reverse Proxy, CORS, Health Aggregator, Log Aggregator
        │  Chặn (403 INTERNAL_ENDPOINT_ONLY): POST /payments, POST /payments/{id}/refund
        │  Không expose route YARP: /internal/*
        ├──► IdentityService (:5004) ──► SQL Server UserDb (:1435)
        ├──► MatchingService (:5002) ──► MongoDB MatchDb (:27018)
        ├──► TripService     (:5001) ──► SQL Server TripDb (:1434)
        └──► PaymentService  (:5003) ──► PostgreSQL PayDb (:5433)
                ▲
                │ Service-to-Service HTTP (JWT riêng ký bởi ServiceAuthorizationHandler, TTL 2 phút):
                │ - Trip ──► Payment: GET /internal/wallets/{riderId}/balance (scope: payments:read)
                │ - Trip ──► Payment: GET /payments/by-trip/{tripId}, /payments/refunds/by-key/{key}
                │
                ▼
         RabbitMQ (:5672) + MassTransit 8 (18 Queue bền vững trong QueueNames.cs)
         (Giao tiếp bất đồng bộ cho Đăng ký ví/tài xế, Báo giá, Tìm tài xế, Thanh toán/Hoàn tiền Saga, Đóng chuyến)
```

### 2. Bảng tổng hợp Kiến trúc, Đồng thời & Design Patterns theo từng Service

| Thành phần | Port | DB Engine (:Port) | Outbox & Poll | Concurrency / Locking chính | Design Patterns nổi bật |
|---|---|---|---|---|---|
| **ApiGateway** | `:5000` | Không có DB | — | `Task.WhenAll` + timeout riêng (`5s` Health, `3s` Logs) | API Gateway (YARP), Gateway Aggregation, Fail-Fast Validation |
| **IdentityService** | `:5004` | SQL Server (`UserDb :1435`) | `OutboxMessages` (filtered index `[ProcessedAt] IS NULL`), `10s`, batch `50` | `sp_getapplock 'IdentityOutboxBackfill'`; Unique `Phone` (`SqlException 2601/2627`) | Clean Architecture, Repository, Transactional Outbox |
| **MatchingService** | `:5002` | MongoDB (`MatchDb :27018`) | Embedded Document Outbox (`quoteResults`, `matchResults`), `1s`, batch `50` | `FindOneAndUpdate` atomic claim + lease `2 phút`; `DuplicateKey` guard; `LastTripEventAt` + `ClosedTripIds` | **Strategy** (`IPricingStrategy`), Selector, Embedded Outbox, Idempotent Consumer, Geo `2dsphere` |
| **TripService** | `:5001` | SQL Server (`TripDb :1434`) | `OutboxMessages`, `UPDLOCK/READPAST` lease `120s`, `5s`, batch `50` | `sp_getapplock 'driver-assignment:{DriverId}'`; `RowVersion`; `WITH (UPDLOCK, ROWLOCK)` | Aggregate Root, **State Pattern** (16 states), **Orchestration Saga**, Outbox, DelegatingHandler |
| **PaymentService** | `:5003` | PostgreSQL (`PayDb :5433`) | `outbox_messages` (`jsonb`), `LIMIT 50 FOR UPDATE SKIP LOCKED`, `5s` | Ordered `ORDER BY id FOR UPDATE`; `pg_advisory_xact_lock`; `xmin` RowVersion; `ON CONFLICT DO NOTHING` | **Factory + Strategy** (`PaymentMethodProcessorFactory`), Unit of Work, Double-Entry Ledger, Idempotent Receiver |

### 3. Danh sách 18 Queue trong `SwiftRide.Contracts.Events.QueueNames`

File: `src/BuildingBlocks/SwiftRide.Contracts/Events/QueueNames.cs`

| Nhóm nghiệp vụ | Queue Name | Event | Producer → Consumer |
|---|---|---|---|
| **Đăng ký** | `payment.user-registered` | `UserRegistered` | Identity → Payment (tạo ví `Account` số dư 0) |
| | `matching.driver-registered` | `DriverRegistered` | Identity → Matching (tạo `Driver` Offline) |
| **Báo giá (Async)** | `matching.quote-requested` | `QuoteRequested` | Trip → Matching (tính Haversine + Pricing Strategy) |
| | `trip.quote-calculated` | `QuoteCalculated` | Matching → Trip (`Requested` → `Quoted`) |
| | `trip.quote-failed` | `QuoteFailed` | Matching → Trip (`Requested` → `Failed`) |
| **Tìm tài xế (Async)** | `matching.match-requested` | `MatchRequested` | Trip → Matching (tìm `Available` gần nhất, trừ `ExcludeDriverIds`) |
| | `trip.driver-matched` | `DriverMatched` | Matching → Trip (`FindingDriver` → `DriverOffered`) |
| | `trip.match-failed` | `MatchFailed` | Matching → Trip (`FindingDriver` → `Failed`) |
| **Vòng đời tài xế** | `matching.trip-accepted` | `TripAccepted` | Trip → Matching (đặt tài xế `Busy` gắn `StatusTripId`) |
| | `matching.trip-closed` | `TripClosed` | Trip → Matching (giải phóng `Available` nếu khớp `StatusTripId`) |
| **Thanh toán Saga** | `payment.ride-completed` | `RideCompleted` | Event tương thích luồng cũ khi hoàn thành chuyến |
| | `payment.process-payment` | `ProcessPayment` | Trip Saga → Payment (thu tiền ví/thẻ) |
| | `trip.process-payment-timed-out` | `ProcessPaymentTimedOut` | Trip Timeout Dispatcher → Trip Saga Consumer (`PaymentUncertain`) |
| | `trip.payment-settled` | `PaymentSettled` | Payment → Trip (`PaymentPending` → `Paid`, phát `TripClosed`) |
| | `trip.payment-failed` | `PaymentFailed` | Payment → Trip (`PaymentPending` → `PaymentFailed`, phát `TripClosed`) |
| **Hoàn tiền Saga** | `payment.refund-payment` | `RefundPayment` | Trip Refund Coordinator → Payment (hoàn tiền sau khi Admin duyệt) |
| | `trip.payment-refunded` | `PaymentRefunded` | Payment → Trip (`RefundPending` → `Refunded`) |
| | `trip.payment-refund-failed` | `PaymentRefundFailed` | Payment → Trip (`RefundPending` → `RefundNeedsAttention`) |

---

## Bộ câu hỏi 1 — Kiến trúc Tổng thể, BuildingBlocks & ApiGateway (`:5000`)

### Câu 1.1 (Cơ bản — Lý thuyết): Hệ thống đang theo phong cách kiến trúc nào? Tại sao tách thành 4 Microservices và dùng Polyglot Persistence?

**Trả lời:**
- **Phong cách kiến trúc:** Microservices theo **Bounded Context (DDD)**, kết hợp **Event-Driven Architecture (EDA)** bất đồng bộ qua RabbitMQ + MassTransit 8 và **API Gateway (YARP)** ở lớp biên.
- **Lý do tách 4 service & chọn 4 database khác nhau (Database-per-Service / Polyglot Persistence):**
  1. `IdentityService` → **SQL Server (`UserDb :1435`)**: quản lý người dùng, vai trò, mật khẩu BCrypt và phát JWT stateless để các service còn lại xác thực độc lập.
  2. `MatchingService` → **MongoDB (`MatchDb :27018`)**: quản lý tọa độ tài xế cập nhật liên tục và định giá; MongoDB hỗ trợ chỉ mục không gian **`2dsphere`**, truy vấn `$nearSphere`, và thao tác nguyên tử trên 1 document cho Embedded Outbox.
  3. `TripService` → **SQL Server (`TripDb :1434`)**: quản lý máy trạng thái 16 bước và điều phối Saga; cần khóa hàng `UPDLOCK/READPAST`, `sp_getapplock` và `RowVersion` trên quan hệ chặt giữa `Trips` – `TripLocations` – `TripFares` – `TripDriverOffers` – `TripStatusHistory` – `PaymentSagas`.
  4. `PaymentService` → **PostgreSQL (`PayDb :5433`)**: quản lý ví và sổ cái kép (Double-Entry Ledger); PostgreSQL mạnh về ACID tiền tệ (`numeric(18,2)`), `SELECT ... FOR UPDATE`, `FOR UPDATE SKIP LOCKED`, `pg_advisory_xact_lock`, `xmin` và kiểu `jsonb`.

---

### Câu 1.2 (Cơ bản — Code & Cấu trúc): Clean Architecture 4 tầng được tổ chức như thế nào? Dependency Rule thể hiện ở đâu?

**Trả lời:**
Cả 4 service nghiệp vụ đều tuân theo cấu trúc 4 project, chiều phụ thuộc chỉ hướng vào lõi `*.Domain`:

```text
*.Api (Controllers, Security, Middleware, Program.cs Composition Root)
  ├──► *.Application (Use Cases / AppServices, DTOs, Interfaces, Saga Logic, Options)
  └──► *.Infrastructure (DbContext / MongoContext, Repositories, Outbox Workers, Consumers, HTTP Clients)
            │
            ▼
       *.Domain (Entities, Aggregate Roots, Value Objects, Enums, State Machine, Domain Rules/Services)
```

- **`*.Domain`:** Thuần C#, không tham chiếu EF Core, MassTransit, MongoDB Driver hay `BuildingBlocks`. Ví dụ: `Trip.cs`, `TripState.cs`, `PaymentSettlement.cs`, `MoneyRules.cs`, `PricingCalculator.cs`, `GeoPoint.cs`.
- **`*.Application`:** Chứa nghiệp vụ use-case và **Ports (Interfaces)** như `ITripRepository`, `IPaymentClient`, `IAccountRepository`, `IUnitOfWork`. Chỉ được phép tham chiếu `*.Domain` và `SwiftRide.Contracts` (thuần C#), tuyệt đối không dính hạ tầng.
- **`*.Infrastructure`:** Cài đặt các Interfaces (Adapters) bằng SQL Server / PostgreSQL / MongoDB / MassTransit / Typed HttpClient.
- **`*.Api`:** Cửa vào HTTP, cấu hình JWT Policies, `ExceptionMiddleware`, và `Program.cs` làm DI Composition Root.

---

### Câu 1.3 (Trung bình — Code `BuildingBlocks`): Tại sao tách `BuildingBlocks` thành `SwiftRide.Contracts` và `SwiftRide.Messaging`? `EventMetadata` và Messaging Pipeline viết ra sao?

**Trả lời:**
1. **Tách `SwiftRide.Contracts` vs `SwiftRide.Messaging`:**
   - `SwiftRide.Contracts` (`src/BuildingBlocks/SwiftRide.Contracts`): **0 NuGet Dependencies**, chỉ chứa hợp đồng giao tiếp thuần C# (`QueueNames.cs`, `IIntegrationEvent`, Event records, `PaymentContracts.cs`, `PaymentProtocol`, `WalletBalanceResponse`). Nhờ vậy tầng `*.Application` tham chiếu được Contracts mà vẫn giữ Clean Architecture (không dính MassTransit/RabbitMQ).
   - `SwiftRide.Messaging` (`src/BuildingBlocks/SwiftRide.Messaging`): chứa hạ tầng RabbitMQ, MassTransit filters, Correlation middleware, Service logs và **base JWT Authentication dùng chung** (`JwtAuthenticationExtensions.cs`: validate fail-fast lúc startup bằng `ValidateOnStart()` yêu cầu `Jwt:Key >= 32 bytes`, khóa cứng `HmacSha256`, giữ nguyên claims `sub`/`name`/`role` với `MapInboundClaims = false`, và chuẩn hóa JSON `401`/`403` qua `OnChallenge`/`OnForbidden`) — chỉ gắn cho `*.Api` và `*.Infrastructure`. Mỗi service chỉ việc tạo 1 file `*Security.cs` (`IdentitySecurity.cs`, `MatchingSecurity.cs`, `TripSecurity.cs`, `PaymentSecurity.cs`) để gọi `AddSwiftRideJwtAuthentication` và khai báo Authorization Policies riêng.
2. **Metadata truy vết chuẩn (`src/BuildingBlocks/SwiftRide.Contracts/Events/EventMetadata.cs`):**
   Mọi Integration Event cài đặt `IIntegrationEvent` với 5 trường bắt buộc:
   - `EventId`: khóa idempotency cho bảng/bộ đệm `ProcessedMessages` ở phía Consumer.
   - `CorrelationId`: mã xuyên suốt 1 quy trình nghiệp vụ (thường là `TripId` hoặc `UserId`).
   - `CausationId`: `EventId` của sự kiện cha gây ra nó (`null` nếu xuất phát từ HTTP request gốc), giúp xác thực nguồn gốc và chuỗi nhân quả.
   - `OccurredAt`: thời điểm UTC phát sinh.
   - `SchemaVersion`: phiên bản payload (`EventSchema.V1 = 1`).
3. **Cấu hình Bus, Retry & Filters (`src/BuildingBlocks/SwiftRide.Messaging/MessagingExtensions.cs`):**
   - Bật `Durable = true`, `PrefetchCount`, `PublisherConfirmation = true`, Exponential Retry (`RetryLimit`, `MinRetryIntervalMs`, `MaxRetryIntervalMs`, `RetryIntervalDeltaMs`).
   - **Điểm tinh tế 1:** Gọi `retry.Ignore<JsonException>()`, `Ignore<ArgumentException>()`, `Ignore<FormatException>()` để đẩy thẳng message lỗi cấu trúc sang **Error Queue (`*_error`)** thay vì retry vô ích.
   - **Điểm tinh tế 2:** `endpoint.UseConsumeFilter(typeof(IntegrationEventConsumeFilter<>), context)` đặt **sau/bên trong `UseMessageRetry`** (*"The log filter runs inside retry so every attempt has its own result"*).
   - Khi `Environment == "Testing"`, tự chuyển từ RabbitMQ sang `bus.UsingInMemory(...)` để test integration độc lập.
4. **Truy vết & Log tập trung:**
   - `CorrelationLoggingMiddleware.cs`: đọc hoặc sinh header `X-Correlation-ID`, tạo logging scope (`RequestCorrelationId`, `TraceId`, `HttpMethod`, `HttpPath`) và ghi vào `ServiceLogStore.cs`.
   - `ServiceLogStore.cs`: giữ tối đa **60 dòng log** gần nhất trên RAM mỗi service; hàm `ShouldRecordHttp` bỏ qua các request `GET` polling thành công (`< 500`) như `/trips/me/current`, `/drivers/me/offers`, `/wallets/me`, `/availability/me` (nhưng **giữ lại** `/internal/wallets/*/balance` và `/admin/*`) để màn hình `/log` không bị nhiễu. `ServiceLogEndpointExtensions.cs` mở `GET /logs` và `POST /logs/clear`.

---

### Câu 1.4 (Trung bình — Bảo mật & Hiệu năng `ApiGateway`): ApiGateway (`:5000`) định tuyến, chặn API nội bộ và gom `/health`, `/logs` như thế nào?

**Trả lời:**
- **Code ở đâu:** `src/ApiGateway/Program.cs`, `src/ApiGateway/appsettings.json`, `src/ApiGateway/Controllers/HealthController.cs`, `src/ApiGateway/Controllers/LogsController.cs`.
- **YARP & Fail-Fast Validation (`Program.cs`):**
  - Lúc khởi động, Gateway kiểm tra 4 key `Services:TripService`, `MatchingService`, `PaymentService`, `IdentityService` có phải URI `http`/`https` hợp lệ không; nếu thiếu/sai sẽ throw `InvalidOperationException` ngay (Fail-Fast), rồi tự nạp địa chỉ vào cấu hình YARP `ReverseProxy:Clusters:{cluster}:Destinations:d1:Address`.
- **Bảo mật biên (Gateway Boundary Security):**
  - **CORS:** chỉ cho phép `http://localhost:5173`.
  - **Middleware chặn nội bộ (`Program.cs`):** Chặn `POST /payments` và `POST /payments/{id}/refund` đi từ ngoài vào với **HTTP `403`** và `{ code: "INTERNAL_ENDPOINT_ONLY" }`.
  - Các route nhạy cảm khác (`/internal/*`, `/drivers/{id}/status`) **không có trong `appsettings.json`**, nên client bên ngoài không thể định tuyến qua Gateway tới được.
- **Hiệu năng & Resilience khi tổng hợp (`HealthController.cs` & `LogsController.cs`):**
  - `GET /health`: dùng **`Task.WhenAll`** gọi song song 4 service với timeout `5s`; trả `200` nếu cả 4 `Healthy` hoặc `503` nếu có bất kỳ service lỗi.
  - `GET /logs?limit=...`: clamp `limit` trong `[1..20]`, gọi song song 4 service bằng `Task.WhenAll` với timeout `3s`, sắp theo thứ tự `identity` → `trip` → `matching` → `payment`. Nếu một service bị tắt, Gateway bắt ngoại lệ riêng từng task và trả `status: "Unreachable"` chứ không làm chết trang `/log`.

---

## Bộ câu hỏi 2 — IdentityService (`:5004` — SQL Server `UserDb :1435`)

### Câu 2.1 (Cơ bản — Lý thuyết & CSDL): IdentityService quản lý bảng dữ liệu nào và xác thực người dùng bằng cơ chế gì?

**Trả lời:**
- **CSDL `UserDb` (`src/IdentityService/IdentityService.Infrastructure/Persistence/Configurations/UserConfigurations.cs`, `OutboxConfiguration.cs`):**
  - `Roles`: `Id` (không tự tăng `ValueGeneratedNever`), `Name` (`max 20`, Unique Index).
  - `Users`: `Id` (PK), `RoleId` (FK tới `Roles`, `DeleteBehavior.Restrict`), `FullName` (`max 100`), `Phone` (`max 15`, `IsUnicode(false)`, **Unique Index**), `PasswordHash` (`max 200`), `IsActive` (`bool`), `CreatedAt`.
  - `OutboxMessages`: `Id`, `Type`, `Payload`, `CorrelationId`, `OccurredAt`, `ProcessedAt`.
- **Băm mật khẩu (`src/IdentityService/IdentityService.Infrastructure/Auth/PasswordHasher.cs`):**
  - Dùng **BCrypt** (`BCrypt.Net.BCrypt.HashPassword(password, workFactor: 11)`): tự sinh salt ngẫu nhiên và nhúng vào chuỗi hash, chống tấn công từ điển/rainbow table mà không cần cột salt riêng.
- **Stateless AuthN bằng JWT (`src/IdentityService/IdentityService.Infrastructure/Auth/JwtTokenService.cs`):**
  - Ký token bằng **HMAC-SHA256** (`Jwt:Key`), chứa claims `sub` (UserId), `name`, `role`, hết hạn theo `Jwt:ExpiresMinutes`.

---

### Câu 2.2 (Cơ bản & Trung bình — Code & Flow): Luồng `POST /auth/register`, `POST /auth/login` và `GET /auth/me` chạy qua những lớp nào?

**Trả lời:**
- **API Controller (`src/IdentityService/IdentityService.Api/Controllers/AuthController.cs`):**
  - `POST /auth/register` → gọi `AuthAppService.RegisterAsync` → trả `201 Created` (`UserDto` chỉ gồm `Id, FullName, Phone, Role` — **không bao giờ trả `PasswordHash`**).
  - `POST /auth/login` → gọi `AuthAppService.LoginAsync` → trả `200 OK` (`LoginResponse` kèm token và user).
  - `GET /auth/me` → gắn `[Authorize]`, lấy `sub` từ `User` claim → gọi `AuthAppService.GetMeAsync`.
- **Business Logic (`src/IdentityService/IdentityService.Application/Services/AuthAppService.cs`):**
  - `RegisterAsync`: trim `FullName` (`1..100` ký tự), validate `Phone` theo regex `^0\d{9}$`, `Password.Length >= 6`, kiểm tra trùng `PhoneExistsAsync`, hash password bằng `IPasswordHasher`, gọi `users.AddAsync(user)`.
  - `LoginAsync`: tìm theo phone, verify BCrypt hash (nếu sai trả `401 INVALID_CREDENTIALS`), kiểm tra `user.IsActive` (nếu false trả `403 ACCOUNT_LOCKED`), sinh JWT qua `ITokenService`.
- **Atomic Persistence (`src/IdentityService/IdentityService.Infrastructure/Repositories/UserRepository.cs`):**
  - `AddAsync(user)` thêm `User` **và** thêm `UserRegistered` (cả Rider và Driver) vào `OutboxMessages`; nếu `RoleId == Role.DriverId` thì thêm tiếp `DriverRegistered` vào `OutboxMessages` — tất cả commit trong **1 `SaveChangesAsync()`** duy nhất.

---

### Câu 2.3 (Trung bình — Bảo mật): IdentityService có những cơ chế bảo mật nào để chống leo thang đặc quyền, khóa tài khoản và bảo vệ Admin mặc định?

**Trả lời:**
1. **Chống tự đăng ký làm Admin:** Trong `AuthAppService.RegisterAsync`, `request.Role.Trim().ToLower()` qua biểu thức `switch` **chỉ chấp nhận `"rider"` hoặc `"driver"`**. Bất kỳ role nào khác (như `"admin"`) đều bị từ chối với `ValidationException` (`400`).
2. **Chặn tài khoản bị vô hiệu hóa (`IsActive = false`):** Trong `LoginAsync`, sau khi kiểm tra mật khẩu đúng, kiểm tra `if (!user.IsActive)` → ném `ForbiddenException("ACCOUNT_LOCKED")` (`403`).
3. **Cấu hình JWT chuẩn hóa (`src/IdentityService/IdentityService.Api/Security/IdentitySecurity.cs` → `JwtAuthenticationExtensions.cs`):**
   - Gọi `services.AddSwiftRideJwtAuthentication(configuration)` để bật `MapInboundClaims = false`, `NameClaimType = "name"`, `RoleClaimType = "role"`, `ClockSkew = TimeSpan.FromSeconds(30)`, khóa cứng `ValidAlgorithms = [SecurityAlgorithms.HmacSha256]`, `Jwt:Key >= 32 bytes` (`ValidateOnStart`) và trả JSON chuẩn cho `401`/`403`.
4. **Cơ chế `AdminBootstrapper` an toàn (`src/IdentityService/IdentityService.Infrastructure/Persistence/AdminBootstrapper.cs`):**
   - Chạy lúc startup sau `MigrateDatabaseAsync()`.
   - Nếu không cấu hình tài khoản Admin trong biến môi trường (`AdminBootstrap:Phone/Password`), hệ thống **tự động vô hiệu hóa (`IsActive = false`) tài khoản Admin demo cố định (`33333333-...-01`)** để tránh lộ tài khoản quản trị mặc định khi lên môi trường thật.
   - Nếu có cấu hình env, kiểm tra SĐT `^0\d{9}$`, tạo mới hoặc kích hoạt/đổi mật khẩu sang cấu hình env. *(Ghi chú code thực tế: dòng 32 kiểm tra `password.Length < 6`, trong khi thông báo lỗi ở dòng 34 ghi `"at least 12 characters"`).*

---

### Câu 2.4 (Nâng cao — Hiệu năng, Đồng thời & Design Patterns): Vì sao tách `UserRegistered` và `DriverRegistered`? Outbox và đăng ký trùng số điện thoại xử lý race condition thế nào?

**Trả lời:**
1. **Tại sao tách 2 event (`UserRegistered` vs `DriverRegistered`):** Theo nguyên tắc **ISP / Bounded Context Separation** — Rider đăng ký chỉ cần PaymentService tạo ví (`UserRegistered` → `payment.user-registered`); còn Driver đăng ký cần cả PaymentService tạo ví **lẫn** MatchingService tạo hồ sơ tài xế (`DriverRegistered` → `matching.driver-registered`). MatchingService không cần biết thông tin của Rider!
2. **Xử lý trùng SĐT đồng thời (Race Condition khi 2 request `register` cùng SĐT chạy song song):**
   - Dù đã check `PhoneExistsAsync` trong `AuthAppService`, 2 thread đồng thời vẫn có thể vượt qua check trước khi commit.
   - Khi `SaveChangesAsync()` xuống SQL Server, **Unique Index** trên `Users.Phone` ném `SqlException` (`Number == 2601 || Number == 2627`). `IdentityService.Api/Middleware/ExceptionMiddleware.cs` bắt đúng 2 mã này để trả HTTP **`409 PHONE_ALREADY_EXISTS`** sạch sẽ thay vì 500.
3. **Hiệu năng Outbox & Locking đa replica (`IdentityOutboxPublisher.cs` & `OutboxConfiguration.cs`):**
   - `OutboxConfiguration.cs` dùng **SQL Server Filtered Index**: `builder.HasIndex(m => m.OccurredAt).HasFilter("[ProcessedAt] IS NULL")`, giúp index chỉ lưu bản ghi chưa gửi, quét cực nhanh.
   - `IdentityOutboxPublisher.cs` chạy nền mỗi **`10 giây`**, lấy batch `50`. Trước khi đọc outbox, gọi `BackfillAsync` mở transaction và khóa phân tán SQL Server:
     `EXEC sp_getapplock @Resource = 'IdentityOutboxBackfill', @LockMode = 'Exclusive', @LockOwner = 'Transaction'`
     để nhiều instance khởi động cùng lúc không backfill trùng bản ghi cho `SeedData` users.
4. **Design Patterns có trong `IdentityService`:** Clean Architecture, Repository Pattern (`IUserRepository`), Transactional Outbox Pattern, Exception Handling Middleware, Fail-Closed Bootstrapping (`AdminBootstrapper`).

---

## Bộ câu hỏi 3 — MatchingService (`:5002` — MongoDB `MatchDb :27018`)

### Câu 3.1 (Cơ bản — Lý thuyết & CSDL): Tại sao MatchingService dùng MongoDB? Cách tổ chức Collections, Indexes và API trạng thái tài xế ra sao?

**Trả lời:**
- **Lý do dùng MongoDB (`MatchDb :27018`):** Truy vấn không gian 2D trên Trái Đất (`2dsphere` + `$nearSphere`) là thế mạnh cốt lõi của MongoDB; tài xế thay đổi vị trí liên tục; đồng thời thao tác nguyên tử trên 1 document giúp làm Embedded Outbox mà không cần Replica Set Multi-Document Transaction.
- **Collections & Indexes (`src/MatchingService/MatchingService.Infrastructure/Mongo/MongoContext.cs`):**
  - Quy ước lưu trữ: CamelCase property, Enum lưu chuỗi (`Available`, `Busy`, `Offline`), Decimal lưu `Decimal128`.
  - `drivers`: chứa `DriverDocument` (có `Location` dạng GeoJSON Point, `Status`, `StatusTripId`, `LastTripEventAt`, `ClosedTripIds`). Tạo index **`2dsphere` trên `Location`**, index trên `Status`, và index kết hợp `(Status, UpdatedAt)`.
  - `quoteResults` & `matchResults`: mỗi collection làm nhiệm vụ kép vừa lưu kết quả + `RequestHash` (deduplication) + payload Outbox (`PublishedAt`, `ClaimedBy`, `ClaimedUntil`, `AttemptCount`, `CreatedAt`), có index cho worker outbox và `TripId`.
- **Quản lý trạng thái tài xế (`src/MatchingService/MatchingService.Api/Controllers/DriverAvailabilityController.cs`):**
  - `GET /availability/me`: lấy trạng thái hiện tại của tài xế đang đăng nhập.
  - `POST /availability/online`: validate `-90 <= Lat <= 90`, `-180 <= Lng <= 180`; nếu đang `Busy` thì chặn **`409 DRIVER_BUSY`** (không cho reset về `Available` giữa chuyến).
  - `POST /availability/offline`: nếu đang `Busy` thì chặn **`409 DRIVER_BUSY`**, ngược lại chuyển về `Offline`.

---

### Câu 3.2 (Trung bình — Design Patterns & Code): Strategy Pattern cho tính giá (`Pricing`) và thuật toán khoảng cách được cài đặt ở đâu, như thế nào?

**Trả lời:**
1. **Strategy Pattern (`src/MatchingService/MatchingService.Domain/Pricing/`):**
   - `IPricingStrategy`: interface khai báo `string Name` và `decimal Calculate(double distanceKm, double durationMin, PricingParameters parameters)`.
   - 3 chiến lược có luật tính tách biệt nhưng vẫn kiểm tra chung tập biên tham số (`distanceKm >= 0`, `durationMin >= 0`, `S >= 1`, `0 <= Eta <= 1`, `Cd/Ct/Cm/Tax >= 0`) qua `PricingCalculator.Calculate`:
     - `StandardPricing` (`"Standard"`): tính giá chuẩn, luôn cố định `S = 1`, `Eta = 1`.
     - `SurgePricing` (`"Surge"`): tính phụ phí cao điểm theo `S`, không áp giảm giá (`Eta = 1`).
     - `PromoPricing` (`"Promo"`): áp giảm giá theo `Eta` trên giá chuẩn, không tính surge (`S = 1`).
   - Công thức tổng quát theo hệ số hiệu lực $(\text{surge}, \text{promo})$ của từng chiến lược:
     $$\text{Price} = ((C_d \times \text{distanceKm} + C_t \times \text{durationMin}) \times \text{surge} + C_m) \times \text{promo} \times (1 + \text{Tax})$$
2. **Selector Pattern (`src/MatchingService/MatchingService.Application/Services/PricingStrategySelector.cs`):**
   - `Select(PricingParameters p)`: nếu `p.S > 1` → chọn `SurgePricing`; nếu `p.Eta < 1` → chọn `PromoPricing`; mặc định → chọn `StandardPricing`.
   - Khi Rider gửi `PromoCode` từ `CreateTripRequest` → `QuoteRequested` → `QuoteRequest`, `QuoteAppService.ResolveEffectiveParameters` kiểm tra mã (`SWIFTRIDE20`/`GIAM20` → `0.8m`, `GIAM10` → `0.9m`, `GIAM50` → `0.5m`; sai mã ném `ValidationException` → `QuoteFailed`) để gán `Eta` trước khi gọi `selector.Select(...)`.
3. **Tính khoảng cách Haversine (`src/MatchingService/MatchingService.Domain/Entities/GeoPoint.cs`):**
   - `DistanceKmTo(GeoPoint other)` dùng bán kính Trái Đất `6371 km` để tính khoảng cách đường chim bay. `QuoteAppService.cs` dùng hằng số `SearchRadiusKm = 5` và `AverageSpeedKmh = 30` (`durationMin = distanceKm / 30 * 60`).
4. **Fail-Fast Validation (`src/MatchingService/MatchingService.Api/Program.cs`):**
   - Khi khởi động, bind `Pricing` từ `appsettings.json` (`Cd=10000, Ct=1000, S=1, Cm=5000, Eta=1, Tax=0.1`) và test ngay `_ = new StandardPricing().Calculate(0, 0, pricingParameters)` để phát hiện cấu hình âm/sai ngay lúc boot.

---

### Câu 3.3 (Trung bình & Nâng cao — Flow & Embedded Outbox): Luồng báo giá (`Quote`) và ghép tài xế (`Match`) bất đồng bộ chạy thế nào? Vì sao MongoDB không cần Multi-Document Transaction vẫn làm được Outbox an toàn?

**Trả lời:**
1. **Luồng Quote (`QuoteRequestedConsumer.cs` & `QuoteOutboxPublisher.cs`):**
   - `TripService` phát `QuoteRequested` vào queue `matching.quote-requested`.
   - `QuoteRequestedConsumer`:
     - Tính **SHA-256 `RequestHash`** của request. Tìm `quoteResults` với `_id = request.EventId.ToString("D")`: nếu đã tồn tại thì đối chiếu `RequestHash` (chặn tái sử dụng `EventId` sai payload) rồi thoát ngay.
     - Gọi `QuoteAppService.CalculateAsync`: kiểm tra có tài xế `Available` trong bán kính `5 km` bằng `AnyAvailableNearAsync`. Làm tròn giá `decimal.Round(..., 2, MidpointRounding.AwayFromZero)` khớp `TripFares` SQL Server.
     - Nếu lỗi nghiệp vụ (`ValidationException` hoặc `NotFoundException` với code `NO_DRIVER_AVAILABLE`) → đóng gói event `QuoteFailed`; thành công → `QuoteCalculated`. *(Lỗi hạ tầng DB sẽ ném ra ngoài để MassTransit retry).*
   - **Single-Document Atomic Outbox:** Ghi đồng thời `Quote` + `RequestHash` (deduplication key) + `EventType`/`Payload` (Outbox) vào **1 `QuoteResultDocument` duy nhất** bằng `InsertOneAsync`. Trong MongoDB, mọi thao tác trên 1 document đều **nguyên tử (Atomic)**, nên không cần Replica Set Transaction!
   - `QuoteOutboxPublisher`: poll mỗi **`1 giây`**, mỗi lần xử lý tối đa `50` record bằng **`FindOneAndUpdateAsync`** lọc `PublishedAt == null && (ClaimedUntil == null || ClaimedUntil < now)`, set `ClaimedBy = owner`, `ClaimedUntil = now + 2 phút`, tăng `AttemptCount`. Gửi RabbitMQ xong mới set `PublishedAt = DateTime.UtcNow`.
2. **Luồng Match (`MatchRequestedConsumer.cs` & `MatchOutboxPublisher.cs`):**
   - Hoạt động tương tự trên collection `matchResults`.
   - `DriverRepository.FindNearestAvailableAsync`: truy vấn `Status == Available & NearSphere(Location, point, maxDistance: radiusKm * 1000) & Nin(Id, excludeDriverIds)` và lấy tài xế gần nhất (`.FirstOrDefaultAsync()`).
   - **Lưu ý thiết kế quan trọng:** Bước `Match` **KHÔNG đổi tài xế sang `Busy`**, chỉ trả ứng viên. Phải đợi tài xế bấm Accept và `TripAccepted` phát ra thì mới đánh dấu `Busy` — tránh khóa cứng tài xế khi Rider chưa đồng ý hoặc hủy trước.

---

### Câu 3.4 (Nâng cao — Bảo mật & Đồng thời): MatchingService xử lý Out-of-Order Events (`TripAccepted` / `TripClosed` / `DriverRegistered`) và bảo vệ API nội bộ như thế nào?

**Trả lời:**
1. **Bảo vệ chống Out-of-Order & Trùng sự kiện (`src/MatchingService/MatchingService.Infrastructure/Repositories/DriverRepository.cs`):**
   - **`DriverRegistered` đến trễ (`RegisterAsync`):** dùng `UpdateOptions { IsUpsert = true }` với toán tử **`SetOnInsert`** (`Status = Offline`). Nếu tài xế đã kịp đăng nhập và bật `Available` trước khi consumer chạy tới, `SetOnInsert` sẽ không làm gì (kèm catch `DuplicateKey` khi cạnh tranh tạo document mới).
   - **`TripAccepted` vs `TripClosed` đảo thứ tự (`ApplyTripAcceptedAsync` & `ApplyTripClosedAsync`):**
     - Lưu `LastTripEventAt` (chuẩn hóa về độ chính xác millisecond BSON qua `ToMongoPrecision`). Filter luôn yêu cầu `LastTripEventAt == null || LastTripEventAt < occurredAt` để sự kiện cũ hơn không ghi đè sự kiện mới hơn.
     - Khi `TripClosed` chạy, ghi `tripId` vào mảng **`ClosedTripIds` (`$addToSet`)**. `ApplyTripAcceptedAsync` kiểm tra `f.Ne("closedTripIds", tripId)` nên `TripAccepted` đến sau khi chuyến đã đóng luôn bị vô hiệu hóa.
     - `ApplyTripClosedAsync` chỉ giải phóng về `Available` nếu khớp **`StatusTripId == tripId`** (hoặc `null` cho dữ liệu legacy), nên `TripClosed` trễ của chuyến A không thể vô tình giải phóng tài xế đang chạy chuyến B!
2. **Bảo mật API (`src/MatchingService/MatchingService.Api/Security/MatchingSecurity.cs`):**
   - `[Authorize(Roles = "Driver")]` cho `DriverAvailabilityController` (`/availability/*`). Mọi luồng cập nhật trạng thái tài xế từ `IdentityService`/`TripService` đều chạy qua RabbitMQ Consumers (`DriverRegisteredConsumer`, `TripAcceptedConsumer`, `TripClosedConsumer`).
   - SHA-256 `RequestHash` trong `QuoteRequestedConsumer` / `MatchRequestedConsumer` ngăn chặn phát hiện payload bị thay đổi khi reuse `EventId`.

---

## Bộ câu hỏi 4 — TripService (`:5001` — SQL Server `TripDb :1434`)

### Câu 4.1 (Cơ bản — Domain & State Pattern): Aggregate Root `Trip` và State Machine (16 trạng thái) được thiết kế như thế nào?

**Trả lời:**
- **Aggregate Root (`src/TripService/TripService.Domain/Entities/Trip.cs`):**
  - Gốc toàn vẹn bọc 4 thực thể con: `TripLocation` (`1-1`), `TripFare` (`1-1`, có `QuotedAt`), `TripDriverOffer` (`1-N`), `TripStatusHistory` (`1-N`). Trong `TripRepository.WithDetails()`, luôn `.Include(...)` đầy đủ các bảng con cùng `History.OrderBy(h => h.Id)`.
  - `public TripStatus Status { get; private set; }` — cấm tuyệt đối code ngoài set trực tiếp `Status`. Mọi chuyển trạng thái phải đi qua method nghiệp vụ và hội tụ về `internal void TransitionTo(TripStatus newStatus, bool isInitial = false)`, nơi tự cập nhật `UpdatedAt` và tự sinh 1 dòng `TripStatusHistory`.
- **State Pattern (`src/TripService/TripService.Domain/States/TripState.cs`):**
  - `CurrentState => TripState.FromStatus(Status)` ánh xạ **16 `TripStatus` → 16 lớp con cụ thể**:
    `RequestedState`, `QuotedState`, `FindingDriverState`, `DriverOfferedState`, `DriverAcceptedState`, `EnRouteState`, `PickedUpState`, `DroppedOffState`, `PaymentPendingState`, `PaidState`, `PaymentFailedState`, `RefundPendingState`, `RefundedState`, `RefundNeedsAttentionState`, `CancelledState`, `FailedState`.
  - Lớp cha `TripState` cài sẵn mọi method chuyển trạng thái là `virtual` và ném `InvalidTripStateException` (`InvalidTransition`). Lớp con chỉ `override` những chuyển đổi hợp lệ (VD: `QuotedState` chỉ mở `Confirm`, `OfferDriver`, `MarkFailed`, `Cancel`; `DriverAcceptedState` chỉ mở `MarkEnRoute`).
  - Lợi ích: Tuân thủ **SRP** & **OCP**, tách biệt hoàn toàn luật chuyển trạng thái khỏi Controller và AppService.

---

### Câu 4.2 (Trung bình — Flow & Business Logic): Phân tích luồng Đặt xe bất đồng bộ, Pre-Confirm kiểm tra ví `WALLET`, Hết hạn báo giá, `Cancel`, và `Reject` tìm tài xế lại?

**Trả lời:**
Xem `src/TripService/TripService.Api/Controllers/TripController.cs` và `src/TripService/TripService.Application/Services/TripAppService.cs`:
1. **Tạo chuyến bất đồng bộ (`POST /trips` → `CreateAsync`):**
   - Kiểm tra Rider không có chuyến nào đang chạy (`GetActiveByRiderAsync`).
   - Gọi `Trip.Create(...)` (`Requested`) + ghi Outbox `QuoteRequested`, lưu chung transaction → trả **HTTP `202 Accepted`**.
   - Khi `QuoteCalculated` / `QuoteFailed` về `TripQuoteResultHandler` (`QuoteResultConsumers.cs`): khóa hàng bằng `WITH (UPDLOCK, ROWLOCK)`, xác thực `CausationId` với `OutboxMessages`, rồi chuyển sang `Quoted` (gán `QuotedAt = DateTime.UtcNow`) hoặc `Failed`. Nếu Trip đã `Cancelled` trước đó → **bỏ qua kết quả trễ**.
2. **Hết hạn báo giá (`QuoteConfirmationTimeoutSeconds`):**
   - Cấu hình trong `TripWorkflowOptions` (`src/TripService/TripService.Api/appsettings.json` hiện đặt `30s` cho demo/test, fallback code là `300s`; `QuoteExpiryPollSeconds = 5`, `QuoteExpiryBatchSize = 50`).
   - **Worker chủ động (`QuoteExpiryWorker.cs` / `QuoteExpiryDispatcher`):** Mỗi `5s` chạy SQL `WITH (UPDLOCK, READPAST, ROWLOCK)` tìm `Trips` đang `Quoted` có `QuotedAt <= DATEADD(second, -timeout, SYSUTCDATETIME())` → load `Fare` → gọi `trip.Cancel()` (qua `QuotedState.Cancel()`) → chuyển `Cancelled`.
   - **Chốt chặn lúc Confirm (`EnsureQuoteNotExpiredAsync`):** Trong `ConfirmAsync`, kiểm tra hạn **trước khi** gọi kiểm tra ví và **ngay sau khi** nhận kết quả từ Payment (tránh trường hợp HTTP mất 2s làm vượt quá hạn). Quá hạn thì tự hủy chuyến và trả **`409 QUOTE_EXPIRED`**.
3. **Confirm & Pre-Check ví `WALLET` (`POST /trips/{id}/confirm` → `ConfirmAsync`):**
   - Nếu `accept: false`: ủy quyền sang `CancelAsync` để tương thích ngược.
   - Nếu `CARD`: yêu cầu `CardToken` (`<= 100` ký tự), bỏ qua check ví.
   - Nếu `WALLET`: không nhận `CardToken`, gọi `paymentClient.GetRiderBalanceAsync` (`GET /internal/wallets/{riderId}/balance`, timeout `3s`). Nếu `wallet.Balance < trip.Fare.Price` → ném **`409 INSUFFICIENT_FUNDS`**, **giữ nguyên `Quoted` và giữ nguyên `QuotedAt` cũ** (không reset đồng hồ 5 phút/30 giây để tránh Rider giữ chuyến vô hạn). Đủ tiền thì gọi `trip.Confirm(WALLET)` + `RequestMatch(trip)` (`FindingDriver` + Outbox `MatchRequested`) → trả **`202 Accepted`**.
4. **Endpoint hủy riêng (`POST /trips/{id}/cancel` → `CancelAsync`):**
   - Kiểm tra `trip.RiderId == riderId`. Nếu đã `Cancelled` → trả `200 OK` **idempotent** (không ghi trùng `TripStatusHistory`).
   - Dù Domain có `Cancel()` ở `DriverOfferedState`, **Application khóa cứng chỉ cho hủy ở 3 trạng thái `{Requested, Quoted, FindingDriver}`**. Nếu hủy khi đã qua `FindingDriver` mà chưa có xử lý offer/giải phóng tài xế sẽ gây lệch trạng thái giữa 2 service.
5. **Từ chối & Tìm lại tài xế (`POST /trips/{id}/driver-reject` → `RejectOfferAsync`):**
   - `trip.RejectOffer(driverId)`. Nếu `Offers.Count >= MaxOfferAttempts` (`3` trong `appsettings.json`, fallback `2`) → `trip.MarkFailed()`; ngược lại gọi `RequestMatch(trip)` chuyển về `FindingDriver` và phát `MatchRequested` với `AttemptNo = Offers.Count + 1` cùng `ExcludeDriverIds`.

---

### Câu 4.3 (Nâng cao — Concurrency & Database Performance): TripService dùng những kỹ thuật khóa và tối ưu nào trên SQL Server để tránh Race Condition?

**Trả lời:**
1. **Chống 1 tài xế nhận 2 chuyến song song (`TripRepository.SaveChangesAsync`, dòng 111–162):**
   - Vì 2 chuyến khác nhau là 2 row khác nhau trong `dbo.Trips`, `RowVersion` trên từng row **không chặn được** việc 1 tài xế accept 2 chuyến cùng tích tắc!
   - Do đó khi `ChangeTracker` thấy `Trip` chuyển `Status` sang `DriverAccepted` hoặc `PaymentPending`, `TripRepository` tự mở transaction, sort `DriverId` tăng dần, và gọi SQL Server Application Lock:
     `EXEC @result = sys.sp_getapplock @Resource='driver-assignment:{driverId:D}', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=5000`
     Sau đó mới truy vấn `AnyAsync` xem tài xế có chuyến active nào khác (`DriverAccepted | EnRoute | PickedUp | DroppedOff | PaymentPending`) không → có thì rollback và ném **`409 DRIVER_BUSY`**.
2. **Atomic Lease Outbox cho nhiều replica (`TripOutboxPublisher.ClaimAsync`):**
   - Dùng CTE kết hợp **`WITH (UPDLOCK, READPAST, ROWLOCK)`** + **`UPDATE ... OUTPUT inserted.Id`** với `ClaimedUntil = DATEADD(second, 120, SYSUTCDATETIME())`: các instance song song bỏ qua hàng đã có instance khác nhận (`READPAST`), không block nhau, và tự thu hồi sau `120s` nếu worker chết.
3. **Consumer Row Lock & Cross-Validation (`TripQuoteResultHandler`, `TripMatchResultHandler`):**
   - Khóa dòng ngay đầu transaction: `SELECT * FROM dbo.Trips WITH (UPDLOCK, ROWLOCK) WHERE Id = {tripId}`, rồi mới nạp bảng con.
   - Kiểm tra `CausationId` có tồn tại đúng trong `OutboxMessages` và khớp `AttemptNo`, tập `ExcludeDriverIds`, chống message giả hoặc trùng gây ghi đè.
4. **Optimistic Concurrency Token (`RowVersion`) & Composite Indexes (`TripConfigurations.cs`, `OutboxMessageConfiguration.cs`):**
   - `RowVersion` (`IsRowVersion()`) trên `Trip` và `PaymentSagaInstance`; `TripService.Api/Middleware/ExceptionMiddleware.cs` bắt `DbUpdateConcurrencyException`, log table & key và trả HTTP `409`.
   - Indexes: `Trips(RiderId, Status)`, `TripDriverOffers(TripId, AttemptNo)` (Unique), `TripDriverOffers(DriverId, Status)`, `TripStatusHistory(TripId)`, `OutboxMessages(ProcessedAt, ClaimedUntil, OccurredAt)`.

---

### Câu 4.4 (Nâng cao — Saga Pattern & Bảo mật nội bộ): Payment & Refund Orchestration Saga và `ServiceAuthorizationHandler` hoạt động như thế nào?

**Trả lời:**
1. **Payment Saga (`PaymentSagaInstance.cs`, `PaymentSagaTransitions.cs`, `TripAppService.MarkDroppedOffAsync`):**
   - Khi tài xế bấm `dropoff`: kiểm tra idempotent nếu đã ở `PaymentPending | Paid | PaymentFailed`; ngược lại chuyển Trip → `PaymentPending`, khởi tạo `PaymentSagaInstance` (`AwaitingPayment`, `PaymentDeadlineAt`, Unique Index trên `TripId` và `CorrelationId`), ghi Outbox `ProcessPayment` (idempotency key `trip:{id}:payment:v1`).
   - Kết quả bình thường về qua `PaymentSettledConsumer` / `PaymentFailedConsumer` → `TripPaymentResultHandler`: kiểm tra trùng trong `ProcessedPaymentResults` (lưu `EventId` + SHA-256 `PayloadHash`), kiểm tra `saga.ProcessPaymentEventId == causationId`, chuyển Trip → `Paid`/`PaymentFailed`, Saga → `Completed`/`Failed`, phát Outbox `TripClosed` (để Matching giải phóng tài xế).
2. **Timeout & Reconciliation (`PaymentSagaTimeoutScheduler.cs`, `ProcessPaymentTimedOutConsumer.cs`, `PaymentSagaReconciler.cs`):**
   - `PaymentSagaTimeoutDispatcher` quét Saga `AwaitingPayment` quá `PaymentDeadlineAt` (dùng `WITH (UPDLOCK, READPAST, ROWLOCK)`) → phát `ProcessPaymentTimedOut` → chuyển Saga sang `PaymentUncertain`. *(Nếu kết quả cuối đã về trước, `PaymentSagaTransitions` xem timeout là stale và giữ nguyên `Completed`/`Failed`/`Compensated`).*
   - `PaymentSagaReconciler` (chạy mỗi **`15 giây`**, phân trang round-robin `offset` tối đa `50` chuyến/lượt) lấy các Saga `PaymentUncertain`, chủ động gọi HTTP `GET /payments/by-trip/{tripId}` sang PaymentService: nếu thấy `SUCCEEDED` hoặc `FAILED` thì gọi `TripPaymentResultHandler.ReconcileAsync` để chốt đơn + phát `TripClosed`.
3. **Admin Refund Saga (`TripRefundCoordinator.cs` & `TripRefundResultHandler.cs`):**
   - Endpoint `POST /trips/{id}/refund-approval` yêu cầu `[Authorize(Roles = "Admin")]` (`TripController.cs`).
   - **Rule bảo toàn tài chính:** `TripRefundCoordinator` kiểm tra Saga ở `Completed`/`NeedsAttention`, đồng thời **gọi HTTP `payments.GetByTripAsync(tripId)` xác minh bên Payment thực sự có khoản thu `SUCCEEDED` khớp `PaymentId`, `TripId`, `Amount`, `Method`** (*"A transport failure must not be interpreted as permission to refund"*).
   - Chuyển Saga → `Compensating`, Trip → `RefundPending`, phát Outbox `RefundPayment` (`trip:{id}:refund:v1`). `TripRefundResultHandler` nhận `PaymentRefunded` → `Refunded` / `Compensated`, hoặc `PaymentRefundFailed` → `RefundNeedsAttention` / `NeedsAttention`. Nếu quá `RefundDeadlineAt`, `PaymentSagaReconciler` tra tiếp `GET /payments/refunds/by-key/{key}` để đối soát!
4. **Bảo mật HTTP gọi đi (`ServiceAuthorizationHandler.cs`):**
   - `ServiceAuthorizationHandler.cs`: gắn trên `IPaymentClient`, tự ký **Service JWT ngắn hạn 2 phút** (`HMAC-SHA256`) với `sub = "trip-service"` và scope `payments:read` (`PaymentProtocol.ReadScope`) phục vụ đọc số dư ví trước confirm, xác minh payment trước khi hoàn tiền và đối soát Saga timeout.
   - `PaymentClient.cs`: thiết lập `RequestTimeout = 3s`, đọc headers trước bằng `HttpCompletionOption.ResponseHeadersRead`, chuẩn hóa lỗi `404` ví → `409 WALLET_NOT_READY`, timeout → `504 PAYMENT_TIMEOUT`, lỗi khác → `502 PAYMENT_UNAVAILABLE` / `PAYMENT_INVALID_RESPONSE`.

---

## Bộ câu hỏi 5 — PaymentService (`:5003` — PostgreSQL `PayDb :5433`)

### Câu 5.1 (Cơ bản — Lý thuyết & Mô hình kế toán): Tại sao PaymentService chọn PostgreSQL và mô hình Double-Entry Ledger? Quy tắc chia tiền tránh lệch 1 xu làm thế nào?

**Trả lời:**
- **Lý do dùng PostgreSQL (`PayDb :5433`):** Đảm bảo ACID nghiêm ngặt cho tiền tệ (`numeric(18,2)`), hỗ trợ khóa bi quan có thứ tự `ORDER BY id FOR UPDATE`, `pg_advisory_xact_lock`, `FOR UPDATE SKIP LOCKED`, `xmin` RowVersion tự nhiên và `jsonb` cho Outbox. Config chuẩn trong `src/PaymentService/PaymentService.Infrastructure/Persistence/Configurations.cs` (`UseSnakeCaseNamingConvention()`, Enum lưu chuỗi in hoa như `WALLET`, `SUCCEEDED`, `CHARGE`).
- **Double-Entry Bookkeeping (`src/PaymentService/PaymentService.Domain/Services/PaymentSettlement.cs`):**
  - Không bao giờ sửa số dư kiểu "cộng trừ trơn" mà không có dấu vết. Mọi giao dịch (`Charge` hoặc `Refund`) phải tạo đủ **3 bút toán `LedgerEntry` có tổng bằng `0`** (`charges.Sum(e => e.Amount) == 0`):
    - Nguồn chi (`Rider` nếu `WALLET`, hoặc tài khoản thanh toán bù trừ `Account.GatewayOwnerId` nếu `CARD`): `-Amount`
    - Tài xế (`Driver`): `+DriverAmount`
    - Nền tảng (`Platform`): `+PlatformAmount`
  - **Không âm trái phép (`ValidateBalances`):** Chỉ duy nhất `OwnerType.Gateway` (tài khoản clearing thẻ quốc tế) được phép mang số dư âm; `Rider`, `Driver`, `Platform` có số dư sau biến động `< 0` sẽ ném `PaymentRuleException`.
- **Quy tắc chia tiền không lệch xu (`src/PaymentService/PaymentService.Domain/Rules/MoneyRules.cs`):**
  - `var driver = decimal.Round(amount * driverRate, 2, MidpointRounding.AwayFromZero);` (`Payment:DriverRate = 0.8` trong `appsettings.json`, bắt buộc `[0..1]` khi startup).
  - `PlatformAmount = amount - driver;` (dùng phần dư thay vì nhân & làm tròn thêm lần thứ 2).
- **Hoàn tiền bảo toàn tỷ lệ lịch sử (`PaymentSettlement.Refund`):** Đảo dấu chính xác 3 `Charge` entries gốc (`-e.Amount`) thay vì tính lại theo `DriverRate` hiện tại (tránh sai lệch nếu hệ thống đổi tỷ lệ hoa hồng sau khi chuyến đã chạy).

---

### Câu 5.2 (Trung bình — Design Patterns & Simulator): Factory + Strategy, Unit of Work và `FakeCardAuthorizationGateway` được cài đặt ra sao?

**Trả lời:**
1. **Factory + Strategy Pattern:**
   - Interface `IPaymentMethodProcessor` định nghĩa `PaymentMethod Method` và `SettleAsync(Payment, CreatePaymentRequest, CancellationToken)`.
   - `WalletPaymentProcessor.cs` xử lý `WALLET` (cấm kèm `CardToken`, gọi `PaymentSettlement.ChargeWallet`).
   - `CardPaymentProcessor.cs` xử lý `CARD` (kiểm tra `options.FakeCard.Enabled`, bắt buộc có `CardToken`, gọi `ICardAuthorizationGateway.AuthorizeAsync`, gọi `PaymentSettlement.ChargeCard`).
   - `PaymentMethodProcessorFactory.cs`: nhận `IEnumerable<IPaymentMethodProcessor>` qua DI, dựng từ điển lookup `ToDictionary(p => p.Method)`. Muốn mở rộng thêm phương thức mới chỉ cần thêm Strategy mới mà không sửa `PaymentCheckoutService`.
2. **Unit of Work (`src/PaymentService/PaymentService.Infrastructure/Repositories/UnitOfWork.cs`):**
   - `ExecuteAsync` mở transaction PostgreSQL, **từ chối nested transaction** (`CurrentTransaction is not null`), chạy callback nghiệp vụ, `SaveChangesAsync()` rồi `CommitAsync()`; gặp lỗi sẽ `RollbackAsync()` và `db.ChangeTracker.Clear()`.
   - `PaymentCheckoutService.cs` tách `CreateAsync` (mở `UnitOfWork` cho HTTP) và `CreateInsideTransactionAsync` (chạy bên trong transaction của `ProcessPaymentConsumer` / `RideCompletedConsumer` để commit chung bảng `Payments`, `Accounts`, `LedgerEntries`, `ProcessedMessages` và `OutboxMessages`).
3. **Deterministic Card Simulator (`src/PaymentService/PaymentService.Infrastructure/Messaging/FakeCardAuthorizationGateway.cs` & `CardAuthorizationResult.cs`):**
   - Hỗ trợ 3 token thử nghiệm (`FakeCardTokens`):
     - `"test-card-approved"` → `Approved` (`SUCCEEDED`, ghi 3 ledger entries từ `Gateway` sang `Driver` + `Platform`).
     - `"test-card-declined"` → `Declined` (`FAILED`, `CARD_DECLINED`).
     - `"test-card-unknown"` → `Unknown`: `CardPaymentProcessor` gọi `payment.BeginAttempt()` (giữ `PENDING`), `PaymentCommandProcessor` ghi `ProcessedMessages` nhưng **không tạo `PaymentSettled`/`PaymentFailed` Outbox** → kích hoạt cơ chế Timeout + `PaymentSagaReconciler` của TripService!
   - Dùng 2 bảng `FakeCardAuthorizations` & `FakeCardRefunds` + `pg_advisory_xact_lock` bên trong transaction hiện hành, đảm bảo tính xác định khi replay.

---

### Câu 5.3 (Nâng cao — Bảo mật): PaymentService tách bạch User Policy, Service Scope Policy, Anti-IDOR, FakeCard Production Guard và Admin Wallet Credit như thế nào?

**Trả lời:**
1. **Fail-Closed & Cấu hình JWT chặt chẽ (`src/PaymentService/PaymentService.Api/Security/PaymentSecurity.cs` & `Program.cs`):**
   - Dùng chung `services.AddSwiftRideJwtAuthentication(configuration)` (bắt buộc `Jwt:Key >= 32 bytes` qua `ValidateOnStart`, khóa cứng `HmacSha256`, chuẩn hóa `OnChallenge` 401 + `WWW-Authenticate: Bearer` và `OnForbidden` 403).
   - Thiết lập `FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()`: mọi endpoint không gắn `[AllowAnonymous]` mặc định đều bị chặn nếu chưa đăng nhập.
2. **Tách bạch 2 hệ thống Policy (`PaymentSecurity.cs`):**
   - **User Policies:** `RiderPolicy` (`PaymentRider`), `WalletPolicy` (`PaymentWallet` — Rider hoặc Driver), `ByTripPolicy` (`PaymentByTrip` — User hoặc Service có `payments:read`).
   - **Service Policies:** kiểm tra bắt buộc `sub == "trip-service"` (hoặc `"identity-service"` đối với ví mới) kèm đúng scope:
     - `PaymentCreate` (`payments:create`) → `POST /payments`
     - `PaymentReadInternal` (`payments:read`) → `GET /internal/wallets/{riderId}/balance`, `GET /payments/refunds/by-key/{key}`
     - `PaymentRefund` (`payments:refund`) → `POST /payments/{id}/refund`
     - `WalletRegistrationProtocol.Policy` (`wallets:register`) → `PUT /internal/accounts/users/{userId}`
   - Kết hợp với middleware chặn ở `ApiGateway` (`403 INTERNAL_ENDPOINT_ONLY` cho `POST /payments` và `/refund`) → **Defense-in-Depth 2 lớp**.
3. **Anti-IDOR (`PaymentAppService.cs` & `PaymentCheckoutService.cs`):**
   - `GET /payments/{id}` kiểm tra `payment.RiderId == riderId`.
   - `GET /payments/by-trip/{tripId}` nếu là User gọi thì chỉ cho phép đúng Rider hoặc Driver của chuyến đó xem.
4. **Chặn giả lập thẻ ở Production (`PaymentService.Api/Program.cs` dòng 16–18):**
   - Validate options lúc startup: `!options.FakeCard.Enabled || builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")`. Bật `FakeCard:Enabled=true` ngoài Dev/Test sẽ làm service từ chối khởi động ngay!
5. **Audit ví từ Admin (`WalletCreditsController.cs` & `WalletCreditService.cs`):**
   - `WalletCreditsController` gắn `[Authorize(Roles = "Admin")]` cho `PUT /admin/wallets/{userId}/balance` và `GET /admin/wallet-credits/{id}`.
   - `WalletCreditService` khóa ví bằng `GetForUpdateAsync`, tính chênh lệch `difference = request.Balance - locked.Balance`, nếu khác 0 mới ghi log vào `wallet_credits` (`AdminId`, `Amount`, `BalanceAfter`, kèm DB check constraint `ck_wallet_credit_amount: amount <> 0`).

---

### Câu 5.4 (Nâng cao — Hiệu năng & Concurrency): PaymentService chống Deadlock, Double-Charge và đảm bảo nhất quán đọc/ghi trên PostgreSQL như thế nào?

**Trả lời:**
1. **Ordered Pessimistic Row Lock chống Deadlock (`src/PaymentService/PaymentService.Infrastructure/Repositories/AccountRepository.cs`):**
   - Khi thanh toán hoặc hoàn tiền phải khóa 3 ví (`Rider/Gateway`, `Driver`, `Platform`). Nếu 2 giao dịch khóa ngược thứ tự nhau dễ dính Deadlock (`40P01`).
   - `GetForUpdateAsync` sắp xếp `accountIds.Distinct().OrderBy(id => id).ToArray()` và thực thi:
     ```sql
     SELECT id, owner_id, owner_type, balance, xmin
     FROM accounts
     WHERE id = ANY(@orderedIds)
     ORDER BY id FOR UPDATE
     ```
     Nhờ khóa luôn được lấy theo thứ tự tăng dần của `Id`, deadlock vòng chờ bị loại bỏ ở cấp DB!
2. **Double Transaction-Scoped Advisory Locks (`PaymentRepository.LockRequestAsync`):**
   - Gọi `SELECT pg_advisory_xact_lock(hashtextextended({resource}, 0))` trên **cả 2 khóa**: `"payment-key:" + key` và `"payment-trip:" + tripId`.
   - Kể cả khi 2 luồng gửi **2 key khác nhau cho cùng 1 chuyến** hoặc **cùng 1 key song song**, PostgreSQL ép xếp hàng tuần tự tới hết transaction; kết hợp Unique Index trên `Payments(TripId)` và `Payments(IdempotencyKey)`.
   - Nếu reuse `IdempotencyKey` với payload khác → ném **`409 IDEMPOTENCY_CONFLICT`**; giống payload → replay trả `200 OK` không trừ tiền lại.
3. **Đọc nhanh vs Đọc nhất quán (`WalletAppService.cs`):**
   - `GetRiderBalanceAsync` (dùng cho bước kiểm tra trước confirm): chỉ đọc 1 con số `Balance` nên dùng `AsNoTracking()` rất nhẹ.
   - `GetMineAsync` (dùng cho màn hình ví người dùng xem số dư + lịch sử giao dịch): chạy trong `unitOfWork.ExecuteAsync` và lấy khóa `GetForUpdateAsync` trước khi đọc `LedgerEntries`, đảm bảo số dư và danh sách bút toán đồng bộ tại cùng 1 thời điểm (không bị đọc "số dư cũ + bút toán mới").
4. **Atomic Upsert ví, Outbox `SKIP LOCKED` & Exception Mapping:**
   - `EnsureUserAccountAsync` (`AccountRepository.cs`): `INSERT INTO accounts ... ON CONFLICT (owner_id, owner_type) DO NOTHING` — nhận `UserRegistered` trùng hoặc trễ không bao giờ reset nhầm số dư.
   - `PaymentOutboxPublisher.cs` (poll `5s`): `SELECT * FROM outbox_messages WHERE processed_at IS NULL ORDER BY occurred_at, id LIMIT 50 FOR UPDATE SKIP LOCKED` kèm partial index `processed_at IS NULL` và cột `jsonb`.
   - `PaymentService.Api/Middleware/ExceptionMiddleware.cs`: bắt riêng `PostgresException.UniqueViolation` (`23505`), `SerializationFailure` (`40001`), `DeadlockDetected` (`40P01`) để trả `409` chuẩn thay vì `500`.

---

## Bộ câu hỏi 6 — Câu hỏi Tổng hợp Nâng cao, Tình huống Sự cố & Trade-offs

### Câu 6.1: Kể trọn vẹn luồng End-to-End của 1 chuyến đi thanh toán `WALLET` từ `POST /trips` tới `TripClosed`?

**Trả lời (8 nhịp):**
1. **`POST /trips` (`202`, `Requested`):** `TripAppService.CreateAsync` tạo `Trip` + Outbox `QuoteRequested`.
2. **Báo giá (`Quoted`):** `TripOutboxPublisher` → `matching.quote-requested` → `QuoteRequestedConsumer` check bán kính `5 km` + Haversine + Pricing Strategy → lưu Mongo `quoteResults` → `QuoteOutboxPublisher` → `trip.quote-calculated` → `TripQuoteResultHandler` (`UPDLOCK, ROWLOCK`) → `Quoted` (`QuotedAt`).
3. **Xác nhận (`POST /trips/{id}/confirm`, `202`, `FindingDriver`):** `ConfirmAsync` check hạn báo giá lần 1 → `GET /internal/wallets/{riderId}/balance` (`3s`, `payments:read`) → check hạn báo giá lần 2 → đủ tiền thì `ConfirmFare` + chuyển `FindingDriver` + Outbox `MatchRequested`.
4. **Ghép tài xế (`DriverOffered`):** `MatchRequestedConsumer` query `$nearSphere` `5 km` trừ `ExcludeDriverIds` → lưu `matchResults` → `MatchOutboxPublisher` → `trip.driver-matched` → `TripMatchResultHandler` tạo offer `Pending` → `DriverOffered`.
5. **Nhận chuyến (`DriverAccepted`):** Tài xế gọi `driver-accept` → `TripRepository.SaveChangesAsync` lấy `sp_getapplock` trên `driver-assignment:{driverId}` → lưu `DriverAccepted` + Outbox `TripAccepted` → Matching (`ApplyTripAcceptedAsync`) gán `Busy` + `StatusTripId`.
6. **Vận hành & Trả khách (`EnRoute` → `PickedUp` → `DroppedOff` → `PaymentPending`):** `MarkDroppedOffAsync` tạo `PaymentSagaInstance` (`AwaitingPayment`) + Outbox `ProcessPayment`.
7. **Thu tiền (`Paid`):** `ProcessPaymentConsumer` lấy `pg_advisory_xact_lock` kép → `WalletPaymentProcessor` + `AccountRepository.GetForUpdateAsync` (`ORDER BY id FOR UPDATE`) → `PaymentSettlement.ChargeWallet` trừ Rider, chia 80/20 vào Driver/Platform (tổng 3 ledger entries = 0) → `ProcessedMessages` + Outbox `PaymentSettled`.
8. **Hoàn tất & Giải phóng tài xế (`TripClosed`):** `PaymentSettledConsumer` → Trip `Paid`, Saga `Completed` + Outbox `TripClosed` → `TripClosedConsumer` (`ApplyTripClosedAsync`) kiểm tra `StatusTripId` & `LastTripEventAt`, ghi `ClosedTripIds` và trả tài xế về `Available`.

---

### Câu 6.2: So sánh 4 cơ chế Outbox khác nhau đang cùng tồn tại trong hệ thống?

| Service | Lưu trữ Outbox | Cơ chế Claim / Lock tránh trùng | Poll & Batch |
|---|---|---|---|
| **IdentityService** | SQL Server (`OutboxMessages`, Filtered Index `[ProcessedAt] IS NULL`) | Backfill dùng `sp_getapplock 'IdentityOutboxBackfill'`; đọc tuần tự | `10s` / `50` |
| **TripService** | SQL Server (`OutboxMessages`, index `(ProcessedAt, ClaimedUntil, OccurredAt)`) | CTE `WITH (UPDLOCK, READPAST, ROWLOCK)` + `UPDATE ... OUTPUT inserted.Id` (lease `120s`) | `5s` / `50` |
| **PaymentService** | PostgreSQL (`outbox_messages`, Partial Index `processed_at IS NULL`, `Payload` kiểu `jsonb`) | `SELECT ... LIMIT 50 FOR UPDATE SKIP LOCKED` trong transaction | `5s` / `50` |
| **MatchingService** | MongoDB Embedded Document (`quoteResults`, `matchResults`) | `FindOneAndUpdateAsync` trên 1 document (`PublishedAt == null`, lease `2 phút`) | `1s` / `50` |

---

### Câu 6.3: Các tình huống sự cố khó (Chaos Questions) & Trade-offs kiến trúc thường bị hỏi trong vấn đáp

1. **"Nếu Rider gọi `/cancel` ĐÚNG LÚC Matching vừa trả `DriverMatched` về thì sao?"**
   - `CancelAsync` giữ nguyên quy tắc chỉ hủy ở `{Requested, Quoted, FindingDriver}` và lưu với `RowVersion`.
   - Nếu `CancelAsync` commit trước: `TripMatchResultHandler` khóa dòng `Trip`, thấy trạng thái là `Cancelled` → rơi vào nhánh kiểm tra an toàn **cố ý bỏ qua kết quả đến muộn** (không tạo offer).
   - Nếu `TripMatchResultHandler` commit trước: `Trip` đã sang `DriverOffered` và `RowVersion` đổi → `CancelAsync` báo lỗi xung đột (`409`) hoặc từ chối hủy vì trạng thái không còn hợp lệ.
2. **"Nếu bước Confirm `WALLET` đang gọi HTTP kiểm tra ví bị chậm 4 giây thì sao?"**
   - `PaymentClient` cắt sau **`3s`** (`RequestTimeout`) → ném `504 PAYMENT_TIMEOUT`, chuyến vẫn ở `Quoted`.
   - Nếu HTTP vừa kịp về sau 2.5s nhưng đã bước qua mốc `QuoteConfirmationTimeoutSeconds`: hàm `EnsureQuoteNotExpiredAsync` chạy **lần thứ 2 ngay sau HTTP call** sẽ tự hủy chuyến về `Cancelled` và trả `409 QUOTE_EXPIRED`.
3. **"Tại sao khi Confirm `WALLET` chỉ kiểm tra số dư mà không trừ tiền hoặc phong tỏa (`Hold`) ngay?"**
   - **Trade-off:** Nếu hold tiền ngay ở `Confirm`, mọi ca hủy ở `FindingDriver`, hết thời gian hoặc `MatchFailed` (không có tài xế) đều phải sinh thêm bút toán giải tỏa hoàn tiền trên sổ cái. Thiết kế hiện tại giữ nguyên tắc **"chỉ phát sinh bút toán kế toán khi cuốc xe hoàn thành (`dropoff`)"** để giữ sổ cái đơn giản & sạch sẽ; nhược điểm là nếu Rider tiêu hết ví ở nơi khác trong lúc đang chạy xe thì sau `dropoff` sẽ chuyển sang `PaymentFailed`. Có thể nâng cấp thêm bảng `WalletHolds` ở giai đoạn sau.
4. **"Vì sao vừa đăng ký tài khoản xong mà gọi đặt xe `WALLET` ngay có thể gặp `409 WALLET_NOT_READY`?"**
   - Đây là **Eventual Consistency**: ví được tạo bất đồng bộ qua `IdentityOutboxPublisher` (poll `10s`) → RabbitMQ → `UserRegisteredConsumer`. Trong khoảng trễ ngắn trước khi Outbox quét và Consumer xử lý xong, ví chưa có trong `PayDb` → `PaymentClient` nhận `404` từ `/internal/wallets/{riderId}/balance` và dịch sang `409 WALLET_NOT_READY` (để user thử lại sau vài giây).
5. **"Nếu RabbitMQ chết hoàn toàn hoặc nhận message hỏng định dạng thì sao?"**
   - RabbitMQ chết: dữ liệu nghiệp vụ vẫn commit an toàn cùng Outbox trong DB của 4 service. Khi RabbitMQ hồi phục, các worker Outbox tự đẩy tiếp.
   - Message hỏng định dạng / sai metadata: `MessagingExtensions.cs` cấu hình `retry.Ignore<JsonException>()`, `ArgumentException`, `FormatException` để đẩy thẳng vào **Error Queue (`*_error`)** tránh retry làm tắc queue. Lỗi hạ tầng tạm thời mới được retry Exponential Backoff.
6. **"Tại sao dùng HTTP Polling ở Frontend (`/trips/me/current`, `/logs`) thay vì SignalR / WebSocket?"**
   - **Trade-off:** HTTP Polling ngắn giữ **ApiGateway YARP hoàn toàn stateless** (không cần Sticky Session hay Redis Backplane cho SignalR khi chạy nhiều instance), dễ kiểm thử từng bước bằng Postman và tập trung nguồn lực vào tính đúng đắn của State Machine, Outbox, Saga và Distributed Lock. Nhiễu log từ các request polling `GET` đã được lọc có chọn lọc tại `ServiceLogStore.ShouldRecordHttp`.
