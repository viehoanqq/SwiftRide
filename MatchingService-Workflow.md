# Tài liệu Workflow & Data Flow của `MatchingService`

Tài liệu này mô tả chi tiết quá trình thực thi thực tế của **MatchingService** trong hệ thống **SwiftRide** theo thứ tự thời gian và luồng dữ liệu (**Workflow & Data Flow**), dựa trên source code sau refactor.

---

## 1. Bức tranh tổng thể & Cơ chế kết nối vào hệ thống

`MatchingService` là microservice chịu trách nhiệm:
1. **Quản lý trạng thái & định vị tài xế** trong MongoDB (`drivers` collection, index `2dsphere` trên `Location` và index trên `Status`).
2. **Tính báo giá chuyến đi (Quote)** theo công thức khoảng cách Haversine + chiến lược giá (`Standard`, `Surge`, `Promo`).
3. **Tìm và ghép tài xế gần nhất (Match)** còn sẵn sàng (`DriverStatus.Available`) trong bán kính tìm kiếm quanh điểm đón.
4. **Đồng bộ vòng đời chuyến đi của tài xế** (`TripAccepted` → `Busy`, `TripClosed` → `Available`) bất đồng bộ qua RabbitMQ + MassTransit.

### Đăng ký Dependency Injection & Message Bus

- Trong `src/MatchingService/MatchingService.Api/Program.cs`:
  - Dòng `9`: gọi `SwiftRide.Messaging.DotEnvLoader.Load();` để nạp biến môi trường từ `.env`.
  - Dòng `12`: gọi `builder.Services.AddInfrastructure(builder.Configuration, builder.Environment);`
  - Dòng `13-14`: đăng ký `MatchAppService` và `QuoteAppService` dạng `Scoped`.
  - Dòng `33`: gọi `builder.Services.AddMatchingSecurity(builder.Configuration);` (`src/MatchingService/MatchingService.Api/Security/MatchingSecurity.cs`, dòng `5-28`), dùng `AddSwiftRideJwtAuthentication` tập trung từ `SwiftRide.Messaging/JwtAuthenticationExtensions.cs` và đăng ký 2 Authorization policy:
    - `MatchingSecurity.DriverRegistrationPolicy` (`"DriverRegistration"`: `sub = "identity-service"`, `scope = "drivers:register"`)
    - `MatchingSecurity.DriverStatusSyncPolicy` (`"DriverStatusSync"`: `sub = "trip-service"`, `scope = "drivers:status"`)
  - Dòng `35-52`: đọc section `"Pricing"` từ cấu hình (`appsettings.json`), khởi tạo `PricingParameters` (Singleton), kiểm tra hợp lệ bằng `new StandardPricing().Calculate(0, 0, pricingParameters)` (dòng `45`), và đăng ký `StandardPricing`, `SurgePricing`, `PromoPricing`, `IPricingStrategySelector` (`PricingStrategySelector`).
  - Dòng `55`: đăng ký `CorrelationLoggingMiddleware` để truy vết HTTP theo `X-Correlation-Id`.
  - Dòng `57`: gọi `await app.Services.InitializeDatabaseAsync();` để tạo MongoDB indexes (`MongoContext.EnsureIndexesAsync`) và seed tài xế mẫu (`SeedDrivers.ApplyAsync`).
  - Dòng `58`: đăng ký `ExceptionMiddleware`.
  - Dòng `68`: gọi `ServiceLogEndpointExtensions.MapSwiftRideLogs(app, "matching-service", "Matching Service (:5002)");` để mở endpoint thu thập log tập trung phục vụ `ApiGateway` (`/logs`) và `LogPage.jsx`.
- Trong `src/MatchingService/MatchingService.Infrastructure/DependencyInjection.cs`:
  - Dòng `18-22`: đăng ký `MongoContext` (Singleton), `IDriverRepository` → `DriverRepository` (Scoped), `DriverAppService` (Scoped), `TripLifecycleHandler` (Scoped), `IQuoteRepository` → `QuoteRepository` (Scoped).
  - Dòng `23-36`: gọi `AddSwiftRideMessaging(...)` đăng ký `ServiceLogStore` và `ServiceLogLoggerProvider` (`MessagingExtensions.cs`, dòng `21-22`), đồng thời cấu hình MassTransit + RabbitMQ với 5 consumer và tên queue từ `SwiftRide.Contracts.Events.QueueNames`:
    - `MatchRequestedConsumer` → `matching.match-requested` (`QueueNames.MatchingMatchRequested`)
    - `QuoteRequestedConsumer` → `matching.quote-requested` (`QueueNames.MatchingQuoteRequested`)
    - `DriverRegisteredConsumer` → `matching.driver-registered` (`QueueNames.MatchingDriverRegistered`)
    - `TripAcceptedConsumer` → `matching.trip-accepted` (`QueueNames.MatchingTripAccepted`)
    - `TripClosedConsumer` → `matching.trip-closed` (`QueueNames.MatchingTripClosed`)
  - Dòng `37-41`: ngoài môi trường `"Testing"`, đăng ký 2 background worker `MatchOutboxPublisher` và `QuoteOutboxPublisher` (`BackgroundService`).
- Trong `src/ApiGateway/appsettings.json` (dòng `22-27`): YARP reverse proxy route `/availability/{**catch-all}` tới cluster `"matching"`, và `src/ApiGateway/Controllers/LogsController.cs` thu thập log từ endpoint log của `MatchingService`. Các endpoint `/match`, `/quote`, `/drivers/{id}/status`, `/internal/drivers/{driverId}` là endpoint nội bộ/trực tiếp của `MatchingService`.

---

## 2. Dữ liệu đầu vào thực tế từ Repository

Các bước trace dưới đây sử dụng dữ liệu thực tế lấy từ các nguồn sau trong repository:

1. **Tọa độ & danh sách tài xế** — từ `tests/MatchingService.Tests/Services/MatchAppServiceTests.cs`:
   - Dòng `26`: `new MatchRequest(10.7725, 106.6980, 5.0)` (`PickupLat = 10.7725`, `PickupLng = 106.6980`, `RadiusKm = 5.0`).
   - Dòng `27-34`: Tài xế 1: `Id = "22222222-0000-0000-0000-000000000001"`, `Name = "Lê Văn Cường"`, `Status = DriverStatus.Available`, `Location = GeoPoint(10.7725, 106.6980)`.
   - Dòng `60-69`: Tài xế 2 (khi tài xế 1 bị exclude): `Id = "22222222-0000-0000-0000-000000000002"`, `Name = "Phạm Minh Dũng"`, `Status = DriverStatus.Available`, `Location = GeoPoint(10.7798, 106.6990)`.
2. **Tọa độ điểm đón / điểm đến khi tạo Trip** — từ `tests/TripService.Tests/Services/TripConfirmWalletTests.cs` (dòng `27-28`):
   - Pickup: `PickupLat = 10.7725m`, `PickupLng = 10.6980m`, `PickupAddress = "Quận 1"`
   - Dropoff: `DropoffLat = 10.7750m`, `DropoffLng = 10.7000m`, `DropoffAddress = "Quận 3"`
3. **Tham số tính giá (Pricing)** — từ `src/MatchingService/MatchingService.Api/appsettings.json` (dòng `8-15`):
   - `Cd = 10000`, `Ct = 1000`, `S = 1`, `Cm = 5000`, `Eta = 1`, `Tax = 0.1`.
4. **Các định danh sinh tại runtime**: `TripId`, `RiderId`, `EventId` là `Guid` được sinh động qua `Guid.NewGuid()` tại thời điểm thực thi (không có giá trị cố định trước khi chạy).

---

## 3. Sơ đồ luồng thực thi & luồng dữ liệu (Mermaid)

### 3.1. Sequence Diagram: Luồng Async Quote & Async Match & Driver Lifecycle

```mermaid
sequenceDiagram
    autonumber
    actor Rider
    participant TripsController
    participant TripAppService
    participant TripConfirmationHelper
    participant TripRepository
    participant TripOutboxPublisher
    participant RabbitMQ
    participant QuoteRequestedConsumer
    participant QuoteAppService
    participant MatchRequestedConsumer
    participant MatchAppService
    participant DriverRepository
    participant MongoDB
    participant QuoteOutboxPublisher
    participant MatchOutboxPublisher
    participant TripQuoteResultHandler
    participant TripMatchResultHandler
    participant TripLifecycleHandler
    participant DriverTripLifecycleUpdater

    %% Async Quote Flow
    Rider->>TripsController: POST /trips (CreateTripRequest)
    TripsController->>TripAppService: CreateAsync(riderId, request)
    TripAppService->>TripRepository: AddOutboxEvent(QuoteRequested) + AddAsync(trip) + SaveChangesAsync()
    TripAppService-->>TripsController: 202 Accepted (CreateTripResponse, Status="Requested")

    TripOutboxPublisher->>RabbitMQ: Publish QuoteRequested (matching.quote-requested)
    RabbitMQ->>QuoteRequestedConsumer: Consume(QuoteRequested)
    QuoteRequestedConsumer->>QuoteAppService: CalculateAsync(QuoteRequest)
    QuoteAppService->>DriverRepository: AnyAvailableNearAsync(pickup, 5)
    DriverRepository->>MongoDB: drivers.Find(Available & NearSphere 5km).AnyAsync()
    MongoDB-->>DriverRepository: true
    QuoteAppService-->>QuoteRequestedConsumer: Quote (Price, DistanceKm, DurationMin, Strategy)
    QuoteRequestedConsumer->>MongoDB: quoteResults.InsertOneAsync(QuoteResultDocument)

    QuoteOutboxPublisher->>MongoDB: FindOneAndUpdateAsync(PublishedAt == null)
    QuoteOutboxPublisher->>RabbitMQ: Publish QuoteCalculated (trip.quote-calculated)
    RabbitMQ->>TripQuoteResultHandler: HandleAsync(QuoteCalculated)
    TripQuoteResultHandler->>TripRepository: Trip.MarkQuoted(TripFare) + SaveChangesAsync()

    %% Async Match Flow
    Rider->>TripsController: POST /trips/{id}/confirm (ConfirmTripRequest)
    TripsController->>TripAppService: ConfirmAsync(tripId, riderId, request)
    TripAppService->>TripConfirmationHelper: RequestMatch(trip)
    TripConfirmationHelper->>TripRepository: AddOutboxEvent(MatchRequested)
    TripAppService-->>TripsController: 202 Accepted (Status="FindingDriver")

    TripOutboxPublisher->>RabbitMQ: Publish MatchRequested (matching.match-requested)
    RabbitMQ->>MatchRequestedConsumer: Consume(MatchRequested)
    MatchRequestedConsumer->>MatchAppService: MatchAsync(MatchRequest)
    MatchAppService->>DriverRepository: FindNearestAvailableAsync(pickup, 5.0, excluded)
    DriverRepository->>MongoDB: drivers.Find(Available & NearSphere & Nin(excluded)).FirstOrDefaultAsync()
    MongoDB-->>DriverRepository: DriverDocument ("Lê Văn Cường")
    DriverRepository-->>MatchAppService: Driver entity
    MatchAppService-->>MatchRequestedConsumer: DriverMatchDto (DistanceKm)
    MatchRequestedConsumer->>MongoDB: matchResults.InsertOneAsync(MatchResultDocument)

    MatchOutboxPublisher->>MongoDB: FindOneAndUpdateAsync(PublishedAt == null)
    MatchOutboxPublisher->>RabbitMQ: Publish DriverMatched (trip.driver-matched)
    RabbitMQ->>TripMatchResultHandler: HandleAsync(DriverMatched)
    TripMatchResultHandler->>TripRepository: Trip.OfferDriver(DriverId, AttemptNo, DistanceKm) + SaveChangesAsync()

    %% Driver Lifecycle Sync
    Note over TripAppService,DriverTripLifecycleUpdater: Khi tài xế nhận chuyến (AcceptOfferAsync) -> Outbox TripAccepted -> matching.trip-accepted
    RabbitMQ->>TripLifecycleHandler: HandleAsync(TripAccepted)
    TripLifecycleHandler->>DriverRepository: ApplyTripAcceptedAsync(driverId, tripId, occurredAt)
    DriverRepository->>DriverTripLifecycleUpdater: UpdateOneAsync(Status=Busy, StatusTripId=tripId)
```

### 3.2. Data Flow Diagram: Outbox & Deduplication trong MongoDB

```mermaid
flowchart LR
    MR["MatchRequested (EventId, TripId, AttemptNo, Lat/Lng, ExcludeDriverIds)"] --> SHA["SHA-256(JsonSerializer.Serialize(request)) -> RequestHash"]
    SHA --> Check{"db.MatchResults\nId == EventId ?"}
    Check -- "Đã tồn tại" --> HashCmp{"RequestHash khớp?"}
    HashCmp -- "Có" --> Return["Return (Outbox sẽ publish bản cũ)"]
    HashCmp -- "Không" --> ThrowDup["Throw InvalidDataException"]
    Check -- "Chưa tồn tại" --> Match["MatchAppService.MatchAsync()"]
    Match -- "Tìm thấy tài xế" --> EvOk["DriverMatched (CausationId = request.EventId)"]
    Match -- "ValidationException / NO_DRIVER_AVAILABLE" --> EvFail["MatchFailed (CausationId = request.EventId)"]
    EvOk --> Doc["Insert MatchResultDocument (Id=EventId, PublishedAt=null)"]
    EvFail --> Doc
    Doc --> Pub["MatchOutboxPublisher (Claim lease 2 phút -> Publish -> Set PublishedAt)"]
```

---

## 4. Trace chi tiết Luồng chính: Ghép tài xế bất đồng bộ (Async Matching Workflow)

Đây là luồng thực thi cốt lõi khi một chuyến đi đã có báo giá (`TripStatus.Quoted`) được Rider xác nhận để tìm tài xế.

### Step 1 — Rider gửi yêu cầu xác nhận chuyến đi

**A. Input source**
- HTTP request `POST /trips/{id}/confirm` từ Rider với body JSON `ConfirmTripRequest(Accept: true, PaymentMethod: "WALLET", CardToken: null)`.
- `UserId` lấy từ JWT claim `"sub"` qua property `UserId` trong `src/TripService/TripService.Api/Controllers/TripController.cs` (dòng `17-18`).

**B. Function invocation**
- Method: `TripsController.Confirm(Guid id, [FromBody] ConfirmTripRequest request, CancellationToken cancellationToken)`
- File: `src/TripService/TripService.Api/Controllers/TripController.cs`, dòng `52-57`.

**C. Internal processing**

```csharp
52:     public async Task<IActionResult> Confirm(Guid id, [FromBody] ConfirmTripRequest request, CancellationToken cancellationToken)
53:     {
54:         var result = await tripService.ConfirmAsync(id, UserId, request, cancellationToken);
55:         return result.Status == "FindingDriver"
56:             ? AcceptedAtAction(nameof(GetById), new { id }, result) : Ok(result);
57:     }
```

- Dòng `54`: Gọi `tripService.ConfirmAsync(id, UserId, request, cancellationToken)`. Kết quả kiểu `ConfirmTripResponse` lưu vào `result`.
- Dòng `55-56`: Nếu `result.Status == "FindingDriver"`, trả HTTP `202 Accepted` kèm header `Location` trỏ tới `GetById`.

**D. Output & E. Next step**
- Chuyển điều khiển vào `TripAppService.ConfirmAsync` (`src/TripService/TripService.Application/Services/TripAppService.cs`, dòng `71`).

---

### Step 2 — `TripAppService` kiểm tra hợp lệ và ghi `MatchRequested` vào Outbox

**A. Input source**
- `tripId` (`Guid`), `riderId` (`Guid`), `request` (`ConfirmTripRequest`), `cancellationToken` (`CancellationToken`).

**B. Function invocation**
- Method: `TripAppService.ConfirmAsync(...)`
- File: `src/TripService/TripService.Application/Services/TripAppService.cs`, dòng `71-99`.

**C. Internal processing**

```csharp
71:     public async Task<ConfirmTripResponse> ConfirmAsync(Guid tripId, Guid riderId, ConfirmTripRequest request,
72:         CancellationToken cancellationToken = default)
73:     {
74:         // Keep legacy accept=false callers on the same authorized cancellation path.
75:         if (!request.Accept)
76:             return new ConfirmTripResponse((await CancelAsync(tripId, riderId)).Status);
77: 
78:         var trip = await trips.GetByIdAsync(tripId)
79:             ?? throw new NotFoundException("TRIP_NOT_FOUND", $"Không tìm thấy chuyến đi với ID {tripId}");
80: 
81:         if (trip.RiderId != riderId)
82:             throw new ForbiddenException("FORBIDDEN", "Bạn không có quyền thao tác trên chuyến đi này.");
83: 
84:         if (trip.Status != TripStatus.Quoted)
85:             throw new InvalidTripStateException(
86:                 $"INVALID_TRIP_STATE: Không thể xác nhận hoặc từ chối chuyến đi khi đang ở trạng thái '{trip.Status}'.");
87: 
88:         await _confirmation.EnsureQuoteNotExpiredAsync(trip);
89:         var paymentMethod = _confirmation.ValidatePaymentRequest(request);
90:         if (paymentMethod == PaymentMethod.Wallet)
91:             await _confirmation.EnsureSufficientWalletBalanceAsync(trip, cancellationToken);
92: 
93:         trip.Confirm(paymentMethod);
94:         trip.Fare!.CardToken = request.CardToken;
95:         _confirmation.RequestMatch(trip);
96: 
97:         await trips.SaveChangesAsync();
98:         return new ConfirmTripResponse(trip.Status.ToString());
99:     }
```

- Dòng `75-76`: Nếu `request.Accept == false`, chuyển sang `CancelAsync(tripId, riderId)`.
- Dòng `78-86`: Tải `Trip` từ `ITripRepository.GetByIdAsync(tripId)`, kiểm tra sở hữu (`trip.RiderId != riderId` → 403 `ForbiddenException`) và trạng thái (`TripStatus.Quoted`).
- Dòng `88-91`: Gọi `TripConfirmationHelper`:
  - `EnsureQuoteNotExpiredAsync(trip)` (`TripConfirmationHelper.cs`, dòng `17-24`): nếu `QuotedAt + timeout <= UtcNow` (mặc định `timeout = 300s`), hủy chuyến và ném `ConflictException("QUOTE_EXPIRED", ...)`.
  - `ValidatePaymentRequest(request)` (`TripConfirmationHelper.cs`, dòng `26-47`): parse `WALLET`/`CARD`, kiểm tra `CardToken`.
  - `EnsureSufficientWalletBalanceAsync(trip, cancellationToken)` (`TripConfirmationHelper.cs`, dòng `49-59`): nếu là `Wallet`, gọi HTTP `IPaymentClient.GetRiderBalanceAsync`, kiểm tra lại hạn báo giá, và so sánh `wallet.Balance < trip.Fare!.Price`.
- Dòng `93-94`: `trip.Confirm(paymentMethod)` chuyển `Fare.Status = FareStatus.Accepted` và `Fare.PaymentMethod = paymentMethod`; gán `CardToken`.
- Dòng `95`: Gọi `_confirmation.RequestMatch(trip)` (`src/TripService/TripService.Application/Services/TripConfirmationHelper.cs`, dòng `61-68`):

```csharp
61:     public void RequestMatch(Trip trip)
62:     {
63:         trip.BeginMatching();
64:         trips.AddOutboxEvent(new MatchRequested(
65:             Guid.NewGuid(), trip.Id, null, DateTime.UtcNow, trip.Id, trip.Offers.Count + 1,
66:             (double)trip.Location.PickupLat, (double)trip.Location.PickupLng,
67:             trip.Offers.Select(o => o.DriverId).ToArray()));
68:     }
```

- Dòng `63`: `trip.BeginMatching()` (`src/TripService/TripService.Domain/Entities/Trip.cs`, dòng `64-71`) kiểm tra `Status` là `Quoted` hoặc `DriverOffered`, `Fare` đã `Accepted`, chưa có offer `Pending`/`Accepted`, rồi gọi `TransitionTo(TripStatus.FindingDriver)`.
- Dòng `64-67`: Tạo `MatchRequested` với `EventId = Guid.NewGuid()`, `CorrelationId = trip.Id`, `CausationId = null`, `AttemptNo = trip.Offers.Count + 1` (lần đầu là `1`), `PickupLat = 10.7725`, `PickupLng = 10.6980`, `ExcludeDriverIds = []` (lần đầu rỗng). Gọi `trips.AddOutboxEvent(...)` thêm `OutboxMessage` vào `TripDbContext`.
- Dòng `97` (`TripAppService.cs`): `await trips.SaveChangesAsync()` commit đồng thời `Trip`, `TripFare`, `TripStatusHistory`, và `OutboxMessage` trong một transaction SQL Server.

**D. Output & E. Next step**
- Trả `ConfirmTripResponse("FindingDriver")`.
- Song song, `TripOutboxPublisher` (`src/TripService/TripService.Infrastructure/Outbox/TripOutboxPublisher.cs`) định kỳ mỗi 5 giây claim `OutboxMessage` chưa xử lý (`ClaimAsync`, dòng `105-137`) và gọi `publisher.Publish(Deserialize<MatchRequested>(message), cancellationToken)` (dòng `53-55`), đẩy message lên RabbitMQ tới queue `matching.match-requested`.

---

### Step 3 — `MatchRequestedConsumer` nhận message từ RabbitMQ & chống trùng lặp

**A. Input source**
- Message `MatchRequested` từ queue `matching.match-requested` (MassTransit `ConsumeContext<MatchRequested>`).

**B. Function invocation**
- Method: `MatchRequestedConsumer.Consume(ConsumeContext<MatchRequested> context)`
- File: `src/MatchingService/MatchingService.Infrastructure/Messaging/MatchRequestedConsumer.cs`, dòng `17-78`.

**C. Internal processing**

```csharp
17:     public async Task Consume(ConsumeContext<MatchRequested> context)
18:     {
19:         var request = context.Message;
20:         if (request.EventId == Guid.Empty || request.TripId == Guid.Empty ||
21:             request.CorrelationId != request.TripId || request.SchemaVersion != EventSchema.V1 ||
22:             request.AttemptNo < 1 || request.ExcludeDriverIds is null ||
23:             request.ExcludeDriverIds.Any(x => x == Guid.Empty) ||
24:             request.ExcludeDriverIds.Distinct().Count() != request.ExcludeDriverIds.Length ||
25:             request.ExcludeDriverIds.Length != request.AttemptNo - 1)
26:             throw new InvalidDataException("Invalid match request metadata.");
27: 
28:         var id = request.EventId.ToString("D");
29:         var hash = Convert.ToHexString(SHA256.HashData(
30:             Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
31:         var existing = await db.MatchResults.Find(x => x.Id == id)
32:             .FirstOrDefaultAsync(context.CancellationToken);
33:         if (existing is not null)
34:         {
35:             EnsureSameRequest(existing, hash);
36:             return; // Its durable outbox will publish the original result.
37:         }
38: 
39:         IIntegrationEvent result;
40:         try
41:         {
42:             var driver = await matches.MatchAsync(new MatchRequest(request.PickupLat, request.PickupLng,
43:                 ExcludeDriverIds: request.ExcludeDriverIds.Select(x => x.ToString("D")).ToList()));
44:             if (!Guid.TryParse(driver.DriverId, out var driverId) || driverId == Guid.Empty ||
45:                 request.ExcludeDriverIds.Contains(driverId) || string.IsNullOrWhiteSpace(driver.Name) ||
46:                 driver.Name.Length > 100 || !double.IsFinite(driver.DistanceKm) || driver.DistanceKm < 0)
47:                 throw new InvalidDataException("Invalid matched driver data.");
48:             result = new DriverMatched(Guid.NewGuid(), request.CorrelationId, request.EventId,
49:                 DateTime.UtcNow, request.TripId, request.AttemptNo, driverId, driver.Name, driver.DistanceKm);
50:         }
51:         catch (AppException ex) when (ex is ValidationException ||
52:             ex is NotFoundException { Code: "NO_DRIVER_AVAILABLE" })
53:         {
54:             result = new MatchFailed(Guid.NewGuid(), request.CorrelationId, request.EventId,
55:                 DateTime.UtcNow, request.TripId, request.AttemptNo, ex.Code);
56:         }
```

- Dòng `19-26`: Lấy `request = context.Message` và kiểm tra toàn bộ metadata invariant: `EventId`, `TripId`, `CorrelationId == TripId`, `SchemaVersion == 1`, `AttemptNo >= 1`, `ExcludeDriverIds` không chứa `Guid.Empty`, không trùng phần tử, và `ExcludeDriverIds.Length == AttemptNo - 1`.
- Dòng `28-37`: Tính `id = request.EventId.ToString("D")` và `hash` (SHA-256 của payload JSON). Truy vấn collection `matchResults` trong MongoDB theo `_id == id`. Nếu đã tồn tại (`existing is not null`), kiểm tra `RequestHash == hash` (`EnsureSameRequest`, dòng `80-84`) rồi return sớm vì outbox document cũ sẽ đảm bảo publish kết quả gốc.
- Dòng `42-43`: Khởi tạo `MatchRequest(PickupLat: 10.7725, PickupLng: 106.6980, RadiusKm: null, ExcludeDriverIds: [...])` và gọi `matches.MatchAsync(...)`.

**D. Output & E. Next step**
- Truyền `MatchRequest` vào `MatchAppService.MatchAsync`.

---

### Step 4 — `MatchAppService` validate tọa độ, bán kính và gọi `DriverRepository`

**A. Input source**
- `MatchRequest(10.7725, 106.6980, null, [])` (từ `MatchRequestedConsumer` hoặc trực tiếp từ `MatchController.Match`).

**B. Function invocation**
- Method: `MatchAppService.MatchAsync(MatchRequest request)`
- File: `src/MatchingService/MatchingService.Application/Services/MatchAppService.cs`, dòng `10-35`.

**C. Internal processing**

```csharp
10:     public async Task<DriverMatchDto> MatchAsync(MatchRequest request)
11:     {
12:         if (!double.IsFinite(request.PickupLat) || !double.IsFinite(request.PickupLng) ||
13:             request.PickupLat is < -90 or > 90 || request.PickupLng is < -180 or > 180)
14:         {
15:             throw new ValidationException("Tọa độ điểm đón không hợp lệ (-90 <= lat <= 90, -180 <= lng <= 180)");
16:         }
17: 
18:         var radius = request.RadiusKm ?? 5.0;
19:         if (!double.IsFinite(radius) || radius <= 0)
20:         {
21:             throw new ValidationException("Bán kính tìm kiếm phải lớn hơn 0");
22:         }
23: 
24:         var excluded = request.ExcludeDriverIds ?? [];
25:         var pickup = new GeoPoint(request.PickupLat, request.PickupLng);
26:         var driver = await driverRepository.FindNearestAvailableAsync(pickup, radius, excluded);
27: 
28:         if (driver?.Location is null)
29:         {
30:             throw new NotFoundException("NO_DRIVER_AVAILABLE", "Không tìm thấy tài xế phù hợp quanh khu vực đón");
31:         }
32: 
33:         var distance = Math.Round(driver.Location.DistanceKmTo(pickup), 2);
34:         return new DriverMatchDto(driver.Id, driver.Name, driver.Status.ToString(), distance, driver.Location);
35:     }
```

- Dòng `12-16`: Kiểm tra `PickupLat` ∈ `[-90, 90]` và `PickupLng` ∈ `[-180, 180]` và phải là số hữu hạn (`double.IsFinite`).
- Dòng `18-22`: Nếu `RadiusKm` là `null` (như khi gọi từ `MatchRequestedConsumer`), mặc định `radius = 5.0` km; kiểm tra `radius > 0` và hữu hạn.
- Dòng `24-26`: Chuẩn bị `excluded` (mặc định `[]`), tạo `pickup = new GeoPoint(10.7725, 106.6980)` và gọi `driverRepository.FindNearestAvailableAsync(pickup, 5.0, excluded)`.
- Dòng `28-31`: Nếu không tìm thấy hoặc `driver.Location` bị null → ném `NotFoundException("NO_DRIVER_AVAILABLE", ...)`.
- Dòng `33-34`: Tính khoảng cách chim bay Haversine qua `driver.Location.DistanceKmTo(pickup)` (`src/MatchingService/MatchingService.Domain/Entities/GeoPoint.cs`, dòng `6-16`), làm tròn 2 chữ số thập phân (`Math.Round(..., 2)`), và trả về `DriverMatchDto`.

**D. Output & E. Next step**
- Để lấy được `driver`, dòng `26` gọi xuống `DriverRepository.FindNearestAvailableAsync`.

---

### Step 5 — `DriverRepository` truy vấn Geospatial `NearSphere` trên MongoDB

**A. Input source**
- `pickup = GeoPoint(10.7725, 106.6980)`, `radiusKm = 5.0`, `excludeDriverIds = []`.

**B. Function invocation**
- Method: `DriverRepository.FindNearestAvailableAsync(GeoPoint pickup, double radiusKm, IReadOnlyCollection<string> excludeDriverIds)`
- File: `src/MatchingService/MatchingService.Infrastructure/Repositories/DriverRepository.cs`, dòng `83-98`.

**C. Internal processing**

```csharp
83:     public async Task<Driver?> FindNearestAvailableAsync(GeoPoint pickup, double radiusKm, IReadOnlyCollection<string> excludeDriverIds)
84:     {
85:         var point = GeoJson.Point(GeoJson.Geographic(pickup.Lng, pickup.Lat));
86:         var builder = Builders<DriverDocument>.Filter;
87: 
88:         var filter = builder.Eq(d => d.Status, DriverStatus.Available)
89:                    & builder.NearSphere(d => d.Location, point, maxDistance: radiusKm * 1000);
90: 
91:         if (excludeDriverIds != null && excludeDriverIds.Count > 0)
92:         {
93:             filter &= builder.Nin(d => d.Id, excludeDriverIds);
94:         }
95: 
96:         var doc = await context.Drivers.Find(filter).FirstOrDefaultAsync();
97:         return doc is null ? null : ToEntity(doc);
98:     }
```

- Dòng `85`: Tạo GeoJSON Point theo thứ tự `(Lng, Lat)` (`106.6980, 10.7725`) — khớp với GeoJSON specification và index `2dsphere` tạo ở `MongoContext.EnsureIndexesAsync` (`MongoContext.cs`, dòng `53`).
- Dòng `88-89`: Lọc tài xế có `Status == DriverStatus.Available` và nằm trong hình cầu bán kính `radiusKm * 1000` mét (`5000` mét). Toán tử `$nearSphere` của MongoDB tự động trả về kết quả **sắp xếp tăng dần theo khoảng cách** từ `point`.
- Dòng `91-94`: Nếu `excludeDriverIds` có phần tử (ví dụ ở `AttemptNo = 2`, chứa `"22222222-0000-0000-0000-000000000001"`), thêm điều kiện `$nin` trên `_id` để loại trừ tài xế đã từ chối.
- Dòng `96-97`: Lấy document đầu tiên (gần nhất) và map sang domain entity `Driver` qua `ToEntity(doc)` (dòng `109-117`).

**D. Output & E. Next step**
- Trả `Driver` ("Lê Văn Cường", `DistanceKm = 0`) về `MatchAppService.MatchAsync`, trả `DriverMatchDto` về `MatchRequestedConsumer.Consume`.

---

### Step 6 — `MatchRequestedConsumer` lưu Atomic Outbox Document vào MongoDB

**A. Input source**
- `driver` (`DriverMatchDto`) hoặc `AppException` (`ValidationException` / `NO_DRIVER_AVAILABLE`) trong `MatchRequestedConsumer.Consume`.

**B. Function invocation**
- Tiếp tục trong `MatchRequestedConsumer.Consume` (`src/MatchingService/MatchingService.Infrastructure/Messaging/MatchRequestedConsumer.cs`, dòng `44-78`).

**C. Internal processing**

```csharp
44:             if (!Guid.TryParse(driver.DriverId, out var driverId) || driverId == Guid.Empty ||
45:                 request.ExcludeDriverIds.Contains(driverId) || string.IsNullOrWhiteSpace(driver.Name) ||
46:                 driver.Name.Length > 100 || !double.IsFinite(driver.DistanceKm) || driver.DistanceKm < 0)
47:                 throw new InvalidDataException("Invalid matched driver data.");
48:             result = new DriverMatched(Guid.NewGuid(), request.CorrelationId, request.EventId,
49:                 DateTime.UtcNow, request.TripId, request.AttemptNo, driverId, driver.Name, driver.DistanceKm);
50:         }
51:         catch (AppException ex) when (ex is ValidationException ||
52:             ex is NotFoundException { Code: "NO_DRIVER_AVAILABLE" })
53:         {
54:             result = new MatchFailed(Guid.NewGuid(), request.CorrelationId, request.EventId,
55:                 DateTime.UtcNow, request.TripId, request.AttemptNo, ex.Code);
56:         }
57: 
58:         // One atomic Mongo insert stores matching result + deduplication key + outbox.
59:         // No multi-document transaction / replica set is required.
60:         var document = new MatchResultDocument
61:         {
62:             Id = id, RequestHash = hash, TripId = request.TripId.ToString("D"),
63:             EventId = result.EventId.ToString("D"),
64:             EventType = result.GetType().Name,
65:             Payload = JsonSerializer.Serialize(result, result.GetType()),
66:             CreatedAt = DateTime.UtcNow
67:         };
68:         try
69:         {
70:             await db.MatchResults.InsertOneAsync(document, cancellationToken: context.CancellationToken);
71:         }
72:         catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
73:         {
74:             existing = await db.MatchResults.Find(x => x.Id == id)
75:                 .FirstAsync(context.CancellationToken);
76:             EnsureSameRequest(existing, hash);
77:         }
```

- Dòng `44-49`: Kiểm tra dữ liệu tài xế hợp lệ và tạo event `DriverMatched` với `CausationId = request.EventId`.
- Dòng `60-70`: Đóng gói `MatchResultDocument` chứa cả khóa chống trùng (`Id = id`, `RequestHash = hash`) và outbox payload (`EventType`, `Payload`, `PublishedAt = null`). Insert nguyên tử 1 document vào collection `matchResults` (không cần MongoDB replica-set transaction).
- Dòng `72-77`: Nếu 2 consumer instance xử lý đồng thời cùng `EventId`, `DuplicateKey` exception được bắt lại và kiểm tra `EnsureSameRequest`.

**D. Output & E. Next step**
- `MatchResultDocument` nằm trong collection `matchResults` với `PublishedAt = null`. `MatchOutboxPublisher` sẽ nhặt và publish lên RabbitMQ.

---

### Step 7 — `MatchOutboxPublisher` claim và publish kết quả sang `TripService`

**A. Input source**
- Collection `matchResults` trong MongoDB (`PublishedAt == null`).

**B. Function invocation**
- Method: `MatchOutboxPublisher.ExecuteAsync(CancellationToken stoppingToken)`
- File: `src/MatchingService/MatchingService.Infrastructure/Messaging/MatchOutboxPublisher.cs`, dòng `15-70`.

**C. Internal processing**

```csharp
26:                     var now = DateTime.UtcNow;
27:                     var owner = Guid.NewGuid().ToString("D");
28:                     var message = await db.MatchResults.FindOneAndUpdateAsync(
29:                         x => x.PublishedAt == null && (x.ClaimedUntil == null || x.ClaimedUntil < now),
30:                         Builders<MatchResultDocument>.Update.Set(x => x.ClaimedBy, owner)
31:                             .Set(x => x.ClaimedUntil, now.AddMinutes(2)).Inc(x => x.AttemptCount, 1),
32:                         new FindOneAndUpdateOptions<MatchResultDocument>
33:                         {
34:                             ReturnDocument = ReturnDocument.After,
35:                             Sort = Builders<MatchResultDocument>.Sort.Ascending(x => x.CreatedAt)
36:                         }, stoppingToken);
37:                     if (message is null) break;
38:                     try
39:                     {
40:                         switch (message.EventType)
41:                         {
42:                             case nameof(DriverMatched):
43:                                 await publisher.Publish(Read<DriverMatched>(message), stoppingToken);
44:                                 break;
45:                             case nameof(MatchFailed):
46:                                 await publisher.Publish(Read<MatchFailed>(message), stoppingToken);
47:                                 break;
48:                             default: throw new InvalidDataException("Unsupported match result type.");
49:                         }
50:                         await db.MatchResults.UpdateOneAsync(x => x.Id == message.Id && x.ClaimedBy == owner,
51:                             Builders<MatchResultDocument>.Update.Set(x => x.PublishedAt, DateTime.UtcNow)
52:                                 .Set(x => x.ClaimedBy, null).Set(x => x.ClaimedUntil, null),
53:                             cancellationToken: stoppingToken);
54:                     }
```

- Dòng `28-36`: Dùng `FindOneAndUpdateAsync` atomic claim 1 document chưa publish và hết hạn lease (`ClaimedUntil < now`), gia hạn lease 2 phút (`now.AddMinutes(2)`) và tăng `AttemptCount`.
- Dòng `40-49`: Deserialize `Payload` thành `DriverMatched` (hoặc `MatchFailed`), kiểm tra `result.EventId` khớp `message.EventId` (`Read<T>`, dòng `72-75`), rồi gọi `IPublishEndpoint.Publish(...)` đẩy lên RabbitMQ.
- Dòng `50-53`: Đánh dấu `PublishedAt = DateTime.UtcNow` và xóa lease. Nếu không có bản ghi nào, vòng lặp ngoài `Task.Delay(TimeSpan.FromSeconds(1), stoppingToken)` (dòng `67`).

**D. Output & E. Next step**
- Event `DriverMatched` được gửi tới queue `trip.driver-matched` (`QueueNames.TripDriverMatched`) bên `TripService`.

---

### Step 8 — `TripMatchResultHandler` xác thực và tạo `TripDriverOffer` trong SQL Server

**A. Input source**
- Message `DriverMatched` (hoặc `MatchFailed`) tiêu thụ bởi `DriverMatchedConsumer` / `MatchFailedConsumer` (`src/TripService/TripService.Infrastructure/Messaging/MatchResultConsumers.cs`, dòng `11-21`).

**B. Function invocation**
- Method: `TripMatchResultHandler.HandleAsync(IIntegrationEvent message, Guid tripId, int attemptNo, CancellationToken ct)`
- File: `src/TripService/TripService.Infrastructure/Messaging/MatchResultConsumers.cs`, dòng `25-79`.

**C. Internal processing**

```csharp
37:         var payload = await db.OutboxMessages.AsNoTracking()
38:             .Where(x => x.Id == message.CausationId && x.Type == nameof(MatchRequested))
39:             .Select(x => x.Payload).SingleOrDefaultAsync(ct);
40:         var request = payload is null ? null : JsonSerializer.Deserialize<MatchRequested>(payload);
41:         if (request is null || request.TripId != tripId || request.AttemptNo != attemptNo ||
42:             request.CorrelationId != message.CorrelationId || request.ExcludeDriverIds is null ||
43:             message is DriverMatched selected && request.ExcludeDriverIds.Contains(selected.DriverId))
44:             throw new InvalidDataException("Match result does not match its original request.");
45: 
46:         await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
47:         var trip = await db.Trips.FromSqlInterpolated(
48:             $"SELECT * FROM dbo.Trips WITH (UPDLOCK, ROWLOCK) WHERE Id = {tripId}")
49:             .SingleOrDefaultAsync(ct) ?? throw new InvalidDataException("Match trip not found.");
50:         await db.Entry(trip).Collection(x => x.Offers).LoadAsync(ct);
...
60:         else if (trip.Status == TripStatus.FindingDriver)
61:         {
62:             if (attemptNo != trip.Offers.Count + 1 ||
63:                 !request.ExcludeDriverIds.ToHashSet().SetEquals(trip.Offers.Select(x => x.DriverId)))
64:                 throw new InvalidDataException("Match result belongs to a different attempt.");
65:             if (message is DriverMatched matched)
66:             {
67:                 var offer = trip.OfferDriver(matched.DriverId, attemptNo, matched.DistanceKm);
68:                 offer.DriverName = matched.DriverName;
69:                 db.TripDriverOffers.Add(offer);
70:             }
71:             else trip.MarkFailed();
72:             await db.SaveChangesAsync(ct); // Offer + state + history commit together.
73:         }
```

- Dòng `37-44`: Đối chiếu `message.CausationId` với `OutboxMessages` gốc (`Type == nameof(MatchRequested)`) để xác thực kết quả thuộc đúng request đã gửi và `DriverId` không nằm trong `ExcludeDriverIds`.
- Dòng `46-50`: Mở transaction SQL Server, khóa dòng `Trips` bằng `WITH (UPDLOCK, ROWLOCK)` và load `Offers`.
- Dòng `65-72`: Khi `trip.Status == TripStatus.FindingDriver`, gọi `trip.OfferDriver(...)` (`Trip.cs`, dòng `73-80` → `Trip.FareAndOffers.cs`, dòng `27-73`) để thêm `TripDriverOffer` (`OfferStatus.Pending`) và chuyển `Trip.Status` sang `TripStatus.DriverOffered`. Commit tất cả cùng `TripStatusHistory`.

**D. Output & E. Next step**
- Chuyến đi chuyển sang `DriverOffered`. Tài xế poll `GET /drivers/me/offers` sẽ thấy lời mời này.

---

## 5. Luồng Báo giá bất đồng bộ (Async Quote Workflow)

Luồng này chạy trước Luồng Matching ngay khi Rider đặt chuyến mới (`POST /trips`):

1. **`TripsController.Create`** (`TripController.cs`, dòng `27-31`) gọi `TripAppService.CreateAsync` (`TripAppService.cs`, dòng `36-66`).
2. `TripAppService.CreateAsync` tạo `Trip` ở trạng thái `TripStatus.Requested`, thêm `QuoteRequested` vào outbox (`TripAppService.cs`, dòng `57-59`), lưu SQL Server và trả `202 Accepted`.
3. `TripOutboxPublisher` (`TripOutboxPublisher.cs`, dòng `56-58`) publish `QuoteRequested` lên queue `matching.quote-requested`.
4. **`QuoteRequestedConsumer.Consume`** (`src/MatchingService/MatchingService.Infrastructure/Messaging/QuoteRequestedConsumer.cs`, dòng `18-75`):
   - Kiểm tra metadata & chống trùng lặp theo `EventId` + `SHA-256` `RequestHash` trong collection `quoteResults` (dòng `20-34`).
   - Gọi `QuoteAppService.CalculateAsync(new QuoteRequest(...))` (dòng `40-41`).
5. **`QuoteAppService.CalculateAsync`** (`src/MatchingService/MatchingService.Application/Services/QuoteAppService.cs`, dòng `27-73`):
   - Validate `TripId`, `Pickup`, `Dropoff` (`ValidateLocation`, dòng `75-90`).
   - Tính `distanceKm = pickup.DistanceKmTo(dropoff)` (dòng `36`). Với `(10.7725, 106.6980)` → `(10.7750, 10.7000)`: `distanceKm > 0`.
   - Kiểm tra có tài xế trong bán kính `SearchRadiusKm = 5` km: `await driverRepository.AnyAvailableNearAsync(pickup, SearchRadiusKm)` (dòng `44-45` → `DriverRepository.cs`, dòng `100-107`). Nếu `false` → ném `NotFoundException("NO_DRIVER_AVAILABLE", ...)`.
   - Tính `durationMin = distanceKm / 30 * 60` (`AverageSpeedKmh = 30`, dòng `54`).
   - Chọn chiến lược giá: `PricingStrategySelector.Select(parameters)` (`PricingStrategySelector.cs`, dòng `11-22`): nếu `S > 1` → `SurgePricing`; nếu `Eta < 1` → `PromoPricing`; ngược lại (với `S = 1, Eta = 1` trong `appsettings.json`) → `StandardPricing`.
   - Tính giá: `PricingCalculator.Calculate(distanceKm, durationMin, parameters)` (`PricingCalculator.cs`, dòng `5-29`):
     `((Cd * distanceKm + Ct * durationMin) * S + Cm) * Eta * (1 + Tax)`.
6. **`QuoteRequestedConsumer`** làm tròn `quote.Price` về 2 chữ số thập phân (`AwayFromZero`, dòng `43`), tạo `QuoteCalculated` (hoặc `QuoteFailed`), và insert nguyên tử `QuoteResultDocument` vào `quoteResults` (dòng `57-74`).
7. **`QuoteOutboxPublisher`** (`QuoteOutboxPublisher.cs`, dòng `15-70`) claim và publish `QuoteCalculated` lên `trip.quote-calculated`.
8. **`TripQuoteResultHandler.HandleAsync`** (`QuoteResultConsumers.cs`, dòng `26-86`) xác thực `CausationId` với `QuoteRequested` trong `OutboxMessages`, khóa dòng `Trips`, và gọi `trip.MarkQuoted(new TripFare { ... })` chuyển `Trip.Status` sang `Quoted`.

---

## 6. Luồng Đồng bộ trạng thái tài xế & Các HTTP Endpoint trực tiếp

### 6.1. Tài xế bật/tắt nhận chuyến ( qua API Gateway → `DriverAvailabilityController`)
- `POST /availability/online` (`src/MatchingService/MatchingService.Api/Controllers/DriverAvailabilityController.cs`, dòng `25-62`):
  - Yêu cầu JWT role `"Driver"`. Kiểm tra tọa độ `(lat, lng)` hợp lệ.
  - Đọc `existing = await driverRepository.GetByIdAsync(driverId)` (dòng `43`). Nếu `existing?.Status == DriverStatus.Busy` → ném `ConflictException("DRIVER_BUSY", ...)` (dòng `44-45`) để tránh ghi đè tài xế đang chở khách về `Available`.
  - Tạo `Driver` với `Status = DriverStatus.Available`, `Location = new GeoPoint(lat, lng)` và gọi `driverRepository.UpsertAsync(driver)` (dòng `59`).
- `POST /availability/offline` (dòng `63-76`): kiểm tra không phải `Busy`, cập nhật `DriverStatus.Offline`.
- `GET /availability/me` (dòng `16-24`): trả về `DriverDto` hiện tại.

### 6.2. Đăng ký tài xế mới (`DriverRegistered`)
- Bất đồng bộ: `DriverRegisteredConsumer` (`DriverRegisteredConsumer.cs`, dòng `7-11`) → `DriverAppService.RegisterAsync` (`DriverAppService.cs`, dòng `11-22`) → `DriverRepository.RegisterAsync` (`DriverRepository.cs`, dòng `14-32`), dùng `SetOnInsert` để tạo tài xế với `Status = DriverStatus.Offline` mà không ghi đè tài xế đã online.
- Đồng bộ HTTP: `PUT /internal/drivers/{driverId:guid}` (`InternalDriversController.cs`, dòng `11, 14-20`, policy `MatchingSecurity.DriverRegistrationPolicy`) gọi cùng `DriverAppService.RegisterAsync`.

### 6.3. Đồng bộ vòng đời chuyến đi (`TripAccepted` & `TripClosed`)
- Khi tài xế nhận chuyến (`TripDriverWorkflowService.AcceptOfferAsync`, `TripDriverWorkflowService.cs`, dòng `47-67`), `TripService` ghi `TripAccepted` vào outbox. Khi chuyến kết thúc thanh toán (`Paid` hoặc `PaymentFailed`), `TripPaymentResultHandler` ghi `TripClosed` vào outbox.
- `TripAcceptedConsumer` / `TripClosedConsumer` (`TripLifecycleConsumers.cs`, dòng `7-17`) gọi `TripLifecycleHandler.HandleAsync` (`TripLifecycleHandler.cs`, dòng `8-31`), rồi gọi `DriverRepository` → `DriverTripLifecycleUpdater` (`DriverTripLifecycleUpdater.cs`):
  - `ApplyTripAcceptedAsync` (dòng `26-49`): chỉ chuyển `Status = Busy`, `StatusTripId = tripId` nếu `LastTripEventAt` cũ hơn `occurredAt`, `tripId` không nằm trong `ClosedTripIds`, và tài xế chưa `Busy` ở chuyến khác.
  - `ApplyTripClosedAsync` (dòng `51-90`): thêm `tripId` vào `ClosedTripIds` (tombstone), và nếu `StatusTripId == tripId` và `occurredAt` mới hơn thì giải phóng tài xế về `Status = Available`, `StatusTripId = null`.

### 6.4. HTTP Endpoints đồng bộ trực tiếp
- `POST /match` (`MatchController.cs`, dòng `13-18`) → `MatchAppService.MatchAsync` (được `MatchingClient.MatchAsync` ở `TripService.Infrastructure/Clients/MatchingClient.cs` gọi với tối đa 3 lần thử khi HTTP >= 500 hoặc timeout 1s/attempt, tổng timeout 3s).
- `POST /quote` (`QuoteController.cs`, dòng `13-19`) → `QuoteAppService.CreateAsync` (lưu `QuoteDocument` vào collection `quotes`; `MatchingClient.GetQuoteAsync` chỉ gọi 1 lần không retry).
- `PUT /drivers/{id}/status` (`DriversController.cs`, dòng `10, 14-19`, policy `MatchingSecurity.DriverStatusSyncPolicy`) → `DriverAppService.UpdateStatusAsync` → `DriverTripLifecycleUpdater.SetTripStatusAsync` (được `DriverStatusClient` gọi nếu cần).

---

## 7. Các nhánh ngoại lệ & luồng thay thế (Exception & Alternative Flows)

1. **Validation Error (`400 Bad Request` hoặc `MatchFailed` / `QuoteFailed`)**:
   - Tọa độ ngoài `[-90, 90]` / `[-180, 180]`, `NaN`/`Infinity`, `RadiusKm <= 0`, hoặc `TripId == Guid.Empty` ném `ValidationException` (`Code = "VALIDATION_ERROR"`).
   - Qua HTTP: `ExceptionMiddleware` (`ExceptionMiddleware.cs`, dòng `13-18`) gán `context.Items["SwiftRideErrorCode"] = ex.Code` (dòng `15`) cho hệ thống correlation/service logging rồi trả `400` với `{ code, message }`.
   - Qua RabbitMQ: `MatchRequestedConsumer` (dòng `51-56`) và `QuoteRequestedConsumer` (dòng `48-53`) bắt `ValidationException` và phát hành `MatchFailed` / `QuoteFailed` với `Reason = "VALIDATION_ERROR"`.
2. **Không tìm thấy tài xế (`NO_DRIVER_AVAILABLE`)**:
   - `MatchAppService.MatchAsync` (dòng `28-31`) và `QuoteAppService.CalculateAsync` (dòng `47-52`) ném `NotFoundException("NO_DRIVER_AVAILABLE", ...)`.
   - Qua RabbitMQ: phát hành `MatchFailed` / `QuoteFailed` với `Reason = "NO_DRIVER_AVAILABLE"`. Bên `TripService`, `TripMatchResultHandler` / `TripQuoteResultHandler` gọi `trip.MarkFailed()` chuyển chuyến sang `TripStatus.Failed`.
3. **Tài xế từ chối Offer & thử lại (`AttemptNo = 2`)**:
   - `TripDriverWorkflowService.RejectOfferAsync` (`TripDriverWorkflowService.cs`, dòng `69-85`): gọi `trip.RejectOffer(driverId)`. Nếu `trip.Offers.Count >= MaxOfferAttempts` (mặc định `2`), gọi `trip.MarkFailed()`. Ngược lại, gọi `confirmationHelper.RequestMatch(trip)` phát hành `MatchRequested` mới với `AttemptNo = 2` và `ExcludeDriverIds = [driverId1]`. `DriverRepository.FindNearestAvailableAsync` loại trừ `driverId1` bằng `builder.Nin(d => d.Id, excludeDriverIds)` và chọn tài xế tiếp theo ("Phạm Minh Dũng").
4. **Rider hủy chuyến khi `MatchRequested` / `QuoteRequested` đang bay**:
   - Nếu `Trip` đã chuyển sang `TripStatus.Cancelled` trước khi kết quả về, `TripMatchResultHandler` (`MatchResultConsumers.cs`, dòng `74-76`) và `TripQuoteResultHandler` (`QuoteResultConsumers.cs`, dòng `73-84`) cố ý bỏ qua kết quả đến muộn mà không ném lỗi.
5. **Trùng lặp message & xung đột `EventId`**:
   - Nếu `EventId` đã có trong `MatchResults` / `QuoteResults` và `RequestHash` khớp → bỏ qua an toàn (idempotent). Nếu `RequestHash` khác → ném `InvalidDataException`.
   - Nếu 2 worker insert cùng lúc → bắt `MongoWriteException` (`ServerErrorCategory.DuplicateKey`) và kiểm tra lại `RequestHash`.
6. **Lỗi hạ tầng & Retry của MassTransit / Outbox**:
   - `MessagingExtensions.cs` (dòng `58-67`): MassTransit retry theo exponential backoff nhưng **không retry** (`retry.Ignore<...>`) đối với `JsonException`, `ArgumentException`, `FormatException` (message lỗi vĩnh viễn sẽ đi vào `{QueueName}_error`). `IntegrationEventConsumeFilter` chạy bên trong vòng retry (dòng `69`) để mỗi lần thử đều được ghi log riêng vào `ServiceLogStore`.
   - Nếu `MatchOutboxPublisher` / `QuoteOutboxPublisher` publish thất bại hoặc crash giữa chừng, lease `ClaimedUntil` (2 phút) sẽ hết hạn để lần poll tiếp theo tự động gửi lại.
7. **Event vòng đời đến sai thứ tự (`TripClosed` trước `TripAccepted`)**:
   - `DriverTripLifecycleUpdater.ApplyTripClosedAsync` ghi `tripId` vào `ClosedTripIds` và cập nhật `LastTripEventAt`. Khi `TripAccepted` đến muộn sau đó, `ApplyTripAcceptedAsync` thấy `tripId` trong `ClosedTripIds` hoặc `LastTripEventAt >= occurredAt` nên bỏ qua, không khóa nhầm tài xế.
