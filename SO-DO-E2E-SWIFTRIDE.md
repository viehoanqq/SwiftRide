# Sơ đồ E2E SwiftRide: đăng ký → đặt xe → hoàn tất chuyến

Đối chiếu source ngày 20/11/2026. Luồng chính bên dưới là WALLET thành công; các nhánh CARD, lỗi và refund ở cuối. Mở Markdown Preview để xem các khối Mermaid thành sơ đồ.

## 1. Cách đọc

```text
API / consumer
 → xử lý nghiệp vụ
 → lưu dữ liệu + Outbox vào DB
 → worker publisher đọc Outbox
 → Publish<TEvent>() lên RabbitMQ
 → exchange của loại message → endpoint exchange → queue
 → consumer của service nhận
 → cập nhật DB của service nhận
```

- **Event/message**: dữ liệu truyền đi, ví dụ `QuoteRequested`.
- **Outbox**: dữ liệu chờ gửi trong DB của service phát; chưa phải queue RabbitMQ.
- **Publisher**: worker đọc Outbox và gọi MassTransit `Publish`.
- **Queue**: nơi broker giữ message cho consumer, ví dụ `matching.quote-requested`.
- **Consumer**: class `IConsumer<QuoteRequested>` nhận loại message đó.
- **Handler/service**: hàm nghiệp vụ được consumer gọi; có thể tiếp tục lưu event kết quả vào Outbox của service mình.
- HTTP 202/200 trả về cho một bước không đồng nghĩa mọi consumer phía sau đã xong.

Các API bên dưới đi qua Gateway `:5000`; Gateway chuyển HTTP đến service. RabbitMQ không đi qua Gateway.

## 2. Bản đồ tổng thể

```mermaid
flowchart TD
    register["Identity: POST /auth/register"] --> identityDb["User + Identity Outbox"]
    identityDb --> identityPub["IdentityOutboxPublisher"]
    identityPub --> userQueue["UserRegistered: payment.user-registered"]
    identityPub --> driverQueue["DriverRegistered: matching.driver-registered"]
    userQueue --> wallet["Payment: tạo ví Rider hoặc Driver, số dư 0"]
    driverQueue --> driver["Matching: tạo hồ sơ Driver"]
    wallet --> prepare["Login; Admin đặt số dư; Driver online"]
    driver --> prepare
    prepare --> create["Trip: POST /trips; Requested + QuoteRequested Outbox"]
    create --> quote["Matching tính giá; kết quả + Mongo Outbox"]
    quote --> quoted["Trip nhận QuoteCalculated; Quoted"]
    quoted --> confirm["POST confirm; WALLET kiểm tra ví bằng HTTP"]
    confirm --> finding["FindingDriver + MatchRequested Outbox"]
    finding --> match["Matching chọn Driver; kết quả + Mongo Outbox"]
    match --> offered["Trip nhận DriverMatched; DriverOffered"]
    offered --> accept["Driver accept; TripAccepted Outbox"]
    accept --> busy["Matching nhận TripAccepted; Busy"]
    accept --> ride["EnRoute → PickedUp → dropoff"]
    ride --> pending["PaymentPending + Saga + ProcessPayment Outbox"]
    pending --> pay["Payment checkout + ledger + kết quả Outbox"]
    pay --> paid["Trip nhận PaymentSettled; Paid + TripClosed Outbox"]
    paid --> available["Matching nhận TripClosed; giải phóng đúng chuyến"]
```

Đặt xe thành công là mốc **DriverAccepted**. Hoàn tất chuyến và thanh toán là mốc **Paid**, sau đó Matching nhận TripClosed để đồng bộ Driver.

## 3. Đăng ký Rider/Driver → ví và hồ sơ

```mermaid
sequenceDiagram
    participant client as Client
    participant identity as Identity
    participant identityDb as UserDb + Outbox
    participant broker as RabbitMQ
    participant payment as Payment
    participant matching as Matching
    client->>identity: POST /auth/register
    identity->>identity: AuthAppService.RegisterAsync
    identity->>identityDb: UserRepository.AddAsync: User + UserRegistered
    opt Role Driver
        identity->>identityDb: Thêm DriverRegistered vào Outbox
    end
    identity-->>client: 201, thông tin User
    identityDb->>identity: IdentityOutboxPublisher đọc tin chưa gửi
    identity->>broker: Publish UserRegistered
    broker->>payment: payment.user-registered
    payment->>payment: UserRegisteredConsumer → RegisterAsync → tạo ví 0
    opt Role Driver
        identity->>broker: Publish DriverRegistered
        broker->>matching: matching.driver-registered
        matching->>matching: DriverRegisteredConsumer → DriverAppService.RegisterAsync
    end
```

| Bước | Service / hàm | Lưu hoặc phát gì? | Code |
| --- | --- | --- | --- |
| Nhận đăng ký | Identity `AuthAppService.RegisterAsync` | Validate phone/password/role; tạo User | [AuthAppService](src/IdentityService/IdentityService.Application/Services/AuthAppService.cs) |
| Lưu đăng ký | `UserRepository.AddAsync` | `db.Users.Add`, `db.OutboxMessages.Add`, cùng SaveChanges | [UserRepository](src/IdentityService/IdentityService.Infrastructure/Repositories/UserRepository.cs) |
| Gửi event | `IdentityOutboxPublisher` | Deserialize và Publish theo Type; UserRegistered cho cả hai role, DriverRegistered riêng Driver | [Publisher](src/IdentityService/IdentityService.Infrastructure/Outbox/IdentityOutboxPublisher.cs) |
| Nhận tạo ví | Payment `UserRegisteredConsumer.Consume` | Queue `payment.user-registered` | [Consumer](src/PaymentService/PaymentService.Infrastructure/Messaging/UserRegisteredConsumer.cs) |
| Tạo ví | `AccountRegistrationService.RegisterAsync` → `AccountRepository.EnsureUserAccountAsync` | Ví 0; ví đã tồn tại không reset số dư | [Service](src/PaymentService/PaymentService.Application/Services/AccountRegistrationService.cs), [repository](src/PaymentService/PaymentService.Infrastructure/Repositories/AccountRepository.cs) |
| Nhận tạo Driver | Matching `DriverRegisteredConsumer.Consume` → `DriverAppService.RegisterAsync` | Queue `matching.driver-registered`; upsert hồ sơ không reset lifecycle đang có | [Consumer](src/MatchingService/MatchingService.Infrastructure/Messaging/DriverRegisteredConsumer.cs), [service](src/MatchingService/MatchingService.Application/Services/DriverAppService.cs) |

Hai message của Driver là hai luồng bất đồng bộ; không bảo đảm hồ sơ Driver và ví xuất hiện cùng lúc. HTTP đăng ký thành công chưa bảo đảm wallet đã sẵn sàng.

## 4. Chuẩn bị trước đặt xe: HTTP, không phát event mới

| API | Service / hàm | Kết quả |
| --- | --- | --- |
| `POST /auth/login` | Identity `AuthAppService.LoginAsync` | JWT; Postman giữ riderToken/driverToken/adminToken |
| `PUT /admin/wallets/{userId}/balance` | Payment `WalletCreditsController.SetBalance` → `WalletCreditService.SetBalanceAsync` | Admin đặt số dư đúng bằng balance; khóa ví, lưu lịch sử cùng transaction |
| `GET /wallets/me` | Payment `WalletsController.GetMine` → `WalletAppService.GetMineAsync` | Xem số dư ví của user trong token |
| `POST /availability/online` | Matching `DriverAvailabilityController.SetOnline` | Lưu Available + tọa độ; Driver Busy bị từ chối |

Code: [WalletCreditsController](src/PaymentService/PaymentService.Api/Controllers/WalletCreditsController.cs), [WalletCreditService](src/PaymentService/PaymentService.Application/Services/WalletCreditService.cs), [DriverAvailabilityController](src/MatchingService/MatchingService.Api/Controllers/DriverAvailabilityController.cs).

Admin đặt số dư là bước chuẩn bị do bạn chủ động gọi, không phải nghiệp vụ tự động sau đăng ký. Đăng ký mặc định tạo ví 0.

## 5. POST /trips → Outbox yêu cầu báo giá → Matching → Outbox trả giá → Trip

Đây là đoạn đọc mẫu cho toàn bộ kiến trúc.

```mermaid
sequenceDiagram
    participant rider as Rider
    participant trip as Trip API + Application
    participant tripDb as TripDb Outbox
    participant tripPub as TripOutboxPublisher
    participant broker as RabbitMQ
    participant matching as Matching consumer + application
    participant mongo as Mongo quoteResults
    participant quotePub as QuoteOutboxPublisher
    participant tripConsumer as Trip QuoteCalculatedConsumer
    rider->>trip: POST /trips
    trip->>trip: TripAppService.CreateAsync
    trip->>tripDb: Requested + history + QuoteRequested, cùng commit
    trip-->>rider: 202, tripId, Requested, chưa có giá
    tripPub->>tripDb: Claim / đọc Outbox chưa xử lý
    tripPub->>broker: Publish QuoteRequested
    broker->>matching: matching.quote-requested → QuoteRequestedConsumer.Consume
    matching->>matching: QuoteAppService.CalculateAsync
    matching->>mongo: QuoteResultDocument: quote + dedup + QuoteCalculated payload
    quotePub->>mongo: Claim document chưa PublishedAt
    quotePub->>broker: Publish QuoteCalculated
    broker->>tripConsumer: trip.quote-calculated
    tripConsumer->>tripConsumer: TripQuoteResultHandler.HandleAsync
    tripConsumer->>tripDb: Fare + Quoted + history, cùng transaction
    rider->>trip: GET /trips/{tripId}
    trip-->>rider: Quoted, fare.price
```

### 5.1. Ai tạo Outbox đầu tiên?

[TripController.Create](src/TripService/TripService.Api/Controllers/TripController.cs) gọi [TripAppService.CreateAsync](src/TripService/TripService.Application/Services/TripAppService.cs).

Trong CreateAsync có `trips.AddOutboxEvent(new QuoteRequested(...))`. [TripRepository.AddOutboxEvent](src/TripService/TripService.Infrastructure/Repositories/TripRepository.cs) chuyển event thành row Outbox chứa Id, Type, Payload và metadata. SaveChanges lưu Trip/history/event cùng đơn vị commit.

**Controller không trực tiếp Publish lên RabbitMQ.** Nó chỉ hoàn thành việc lưu yêu cầu và trả HTTP.

### 5.2. Ai gửi QuoteRequested?

[TripOutboxPublisher](src/TripService/TripService.Infrastructure/Outbox/TripOutboxPublisher.cs), trong `DispatchAsync`:

```csharp
case nameof(QuoteRequested):
    await publisher.Publish(Deserialize<QuoteRequested>(message), cancellationToken);
    break;
```

Publisher phát **loại message QuoteRequested**. Queue nhận là **matching.quote-requested**, không phải một queue tên TripOutboxPublisher.

### 5.3. Ai nhận và tính giá?

[QuoteRequestedConsumer.Consume](src/MatchingService/MatchingService.Infrastructure/Messaging/QuoteRequestedConsumer.cs) nhận message, kiểm tra metadata và request trùng, rồi gọi [QuoteAppService.CalculateAsync](src/MatchingService/MatchingService.Application/Services/QuoteAppService.cs).

Consumer tạo một trong hai kết quả:

- Thành công: `new QuoteCalculated(...)`.
- Lỗi nghiệp vụ được xử lý như không có Driver/validation: `new QuoteFailed(...)`.

Sau đó `db.QuoteResults.InsertOneAsync(document, ...)` lưu **một document MongoDB** gồm dữ liệu quote, key chống trùng, EventType và Payload kết quả.

**Đây chính là Outbox phía Matching**, nằm cùng document kết quả, không phải bảng SQL `OutboxMessages` như phía Trip.

### 5.4. Ai gửi giá về Trip, ai nhận?

[QuoteOutboxPublisher](src/MatchingService/MatchingService.Infrastructure/Messaging/QuoteOutboxPublisher.cs) đọc document chưa publish, phát QuoteCalculated hoặc QuoteFailed.

| Event | Queue ở Trip | Consumer | Hàm tiếp theo |
| --- | --- | --- | --- |
| QuoteCalculated | trip.quote-calculated | QuoteCalculatedConsumer | TripQuoteResultHandler.HandleAsync |
| QuoteFailed | trip.quote-failed | QuoteFailedConsumer | TripQuoteResultHandler.HandleAsync |

Cả consumer và handler nằm trong [QuoteResultConsumers.cs](src/TripService/TripService.Infrastructure/Messaging/QuoteResultConsumers.cs).

Handler kiểm tra event tương ứng đúng request/chuyến, khóa Trip và cập nhật Fare/state/history. Thành công: Requested → Quoted. Kết quả thất bại hợp lệ: Failed. Kết quả đến sau khi Rider hủy không được khôi phục chuyến.

**Kết thúc bước nhận giá không phát MatchRequested ngay.** Phải đợi Rider confirm.

## 6. Confirm → kiểm tra ví → yêu cầu tìm tài xế → DriverOffered

```mermaid
sequenceDiagram
    participant rider as Rider
    participant trip as Trip
    participant payment as Payment HTTP
    participant tripPub as TripOutboxPublisher
    participant broker as RabbitMQ
    participant matching as Matching
    participant matchPub as MatchOutboxPublisher
    rider->>trip: POST /trips/{id}/confirm
    trip->>trip: TripAppService.ConfirmAsync
    opt PaymentMethod WALLET
        trip->>payment: PaymentClient.GetRiderBalanceAsync
        payment-->>trip: Số dư ví
    end
    trip->>trip: RequestMatch: FindingDriver + MatchRequested Outbox
    trip-->>rider: 202 FindingDriver
    tripPub->>broker: Publish MatchRequested
    broker->>matching: matching.match-requested
    matching->>matching: MatchRequestedConsumer → MatchAppService.MatchAsync
    matching->>matching: Lưu MatchResultDocument + DriverMatched payload
    matchPub->>broker: Publish DriverMatched
    broker->>trip: trip.driver-matched
    trip->>trip: DriverMatchedConsumer → TripMatchResultHandler.HandleAsync
    trip->>trip: Lưu offer + DriverOffered + history
    rider->>trip: GET /trips/{id}
    trip-->>rider: DriverOffered
```

| Bước | Hàm / code | Chi tiết |
| --- | --- | --- |
| Confirm | [TripAppService.ConfirmAsync](src/TripService/TripService.Application/Services/TripAppService.cs) | Kiểm tra owner, state, hạn; accept=false đi luồng hủy |
| Kiểm tra ví WALLET | [PaymentClient.GetRiderBalanceAsync](src/TripService/TripService.Infrastructure/Clients/PaymentClient.cs) | HTTP `/internal/wallets/{riderId}/balance`, timeout 3s; không queue, không giữ tiền |
| Tạo yêu cầu tìm | `TripAppService.RequestMatch` | Chuyển FindingDriver, lưu MatchRequested có AttemptNo và danh sách loại trừ |
| Gửi yêu cầu | `TripOutboxPublisher.DispatchAsync` | Publish MatchRequested → matching.match-requested |
| Nhận Matching | [MatchRequestedConsumer.Consume](src/MatchingService/MatchingService.Infrastructure/Messaging/MatchRequestedConsumer.cs) | Dedup, gọi MatchAppService.MatchAsync |
| Tìm gần nhất | [MatchAppService](src/MatchingService/MatchingService.Application/Services/MatchAppService.cs) → [DriverRepository.FindNearestAvailableAsync](src/MatchingService/MatchingService.Infrastructure/Repositories/DriverRepository.cs) | Driver Available gần pickup, loại những Driver đã thử |
| Lưu kết quả/outbox | `db.MatchResults.InsertOneAsync` | Mongo MatchResultDocument chứa DriverMatched hoặc MatchFailed |
| Gửi kết quả | [MatchOutboxPublisher](src/MatchingService/MatchingService.Infrastructure/Messaging/MatchOutboxPublisher.cs) | DriverMatched → trip.driver-matched; MatchFailed → trip.match-failed |
| Trip nhận | [DriverMatchedConsumer / MatchFailedConsumer](src/TripService/TripService.Infrastructure/Messaging/MatchResultConsumers.cs) | Gọi TripMatchResultHandler.HandleAsync |
| Trip áp kết quả | `TripMatchResultHandler.HandleAsync` | Kiểm tra request/attempt, lưu offer + DriverOffered hoặc Failed, cùng history |

Thiếu tiền: confirm giữ Quoted, không lưu MatchRequested. CARD không dùng precheck số dư ví Rider này.

**DriverMatched mới là chọn ứng viên và tạo lời mời, chưa phải Driver đã nhận chuyến.** Matching không chọn dựa trên tài khoản đang login trong Postman.

## 7. Driver nhận chuyến → TripAccepted → Matching Busy

```text
Driver GET /drivers/me/offers
  → TripAppService.GetOffersAsync
  → lấy offer thuộc Driver trong JWT, tìm đúng TripId

Driver POST /trips/{id}/driver-accept
  → TripController.AcceptOffer
  → TripAppService.AcceptOfferAsync
  → kiểm tra offer và chống nhận hai chuyến đồng thời
  → lưu DriverAccepted + history + Outbox TripAccepted
  → trả HTTP 200

TripOutboxPublisher.DispatchAsync
  → Publish<TripAccepted>
  → queue matching.trip-accepted
  → Matching TripAcceptedConsumer.Consume
  → TripLifecycleHandler.HandleAsync
  → repository cập nhật lifecycle Driver / Busy
```

Code: [TripAppService](src/TripService/TripService.Application/Services/TripAppService.cs), [TripLifecycleConsumers](src/MatchingService/MatchingService.Infrastructure/Messaging/TripLifecycleConsumers.cs), [TripLifecycleHandler](src/MatchingService/MatchingService.Application/Services/TripLifecycleHandler.cs), [DriverRepository](src/MatchingService/MatchingService.Infrastructure/Repositories/DriverRepository.cs).

Luồng này không có một event ACK nghiệp vụ riêng trả về Trip. MassTransit ACK message sau khi consumer xử lý thành công. HTTP accept đã trả trước khi Matching nhất thiết hoàn tất cập nhật Busy.

## 8. Di chuyển, đón khách và dropoff

| API Driver | Hàm TripAppService | State / phát message |
| --- | --- | --- |
| `POST /trips/{id}/en-route` | MarkEnRouteAsync → ApplyDriverActionAsync | DriverAccepted → EnRoute; lưu DB/history |
| `POST /trips/{id}/pickup` | MarkPickedUpAsync → ApplyDriverActionAsync | EnRoute → PickedUp; lưu DB/history |
| `POST /trips/{id}/dropoff` | MarkDroppedOffAsync | DroppedOff → PaymentPending; lưu Saga + ProcessPayment vào Outbox |

En-route và pickup không tạo event mới trong luồng hiện tại. Dropoff mới bắt đầu thu tiền.

Trong [MarkDroppedOffAsync](src/TripService/TripService.Application/Services/TripAppService.cs):

```csharp
trip.MarkDroppedOff();
paymentSagas.Add(PaymentSagaInstance.Start(trip.Id, commandId, deadline, now));
trips.AddOutboxEvent(new ProcessPayment(
    commandId, trip.Id, null, now,
    trip.Id, trip.RiderId, driverId, trip.Fare.Price, paymentMethod,
    PaymentProtocol.TripPaymentKey(trip.Id), deadline, trip.Fare.CardToken));
await trips.SaveChangesAsync();
```

Đoạn trên lưu state/history/Saga/Outbox trong DB Trip; chưa trực tiếp thu tiền. Luồng dropoff mới dùng **ProcessPayment**, không phải phát RideCompleted rồi phát ProcessPayment thêm lần nữa.

## 9. Payment xử lý → kết quả về Trip → TripClosed về Matching

```mermaid
sequenceDiagram
    participant tripPub as TripOutboxPublisher
    participant broker as RabbitMQ
    participant pay as Payment consumer
    participant payDb as PayDb + Outbox
    participant payPub as PaymentOutboxPublisher
    participant trip as Trip result consumer
    participant tripDb as TripDb + Outbox
    participant matching as Matching
    tripPub->>broker: Publish ProcessPayment
    broker->>pay: payment.process-payment
    pay->>pay: ProcessPaymentConsumer.Consume
    pay->>pay: PaymentCommandProcessor.HandleAsync
    pay->>pay: PaymentCheckoutService.CreateInsideTransactionAsync
    pay->>payDb: Payment + balances + ledger + processed message + PaymentSettled Outbox
    payPub->>payDb: Đọc Outbox chưa gửi
    payPub->>broker: Publish PaymentSettled
    broker->>trip: trip.payment-settled
    trip->>trip: PaymentSettledConsumer → TripPaymentResultHandler.HandleAsync
    trip->>tripDb: Paid + Saga Completed + history + TripClosed Outbox
    tripPub->>tripDb: Đọc TripClosed
    tripPub->>broker: Publish TripClosed
    broker->>matching: matching.trip-closed
    matching->>matching: TripClosedConsumer → TripLifecycleHandler.HandleAsync
    matching->>matching: Giải phóng Driver chỉ khi đúng lifecycle chuyến
```

### 9.1. Consumer Payment gọi tới đâu?

[ProcessPaymentConsumer.Consume](src/PaymentService/PaymentService.Infrastructure/Messaging/ProcessPaymentConsumer.cs) kiểm tra metadata/key, dựng CreatePaymentRequest và gọi `PaymentCommandProcessor.HandleAsync`.

**Lưu ý vị trí file:** `PaymentCommandProcessor` hiện nằm chung trong [RideCompletedConsumer.cs](src/PaymentService/PaymentService.Infrastructure/Messaging/RideCompletedConsumer.cs). Tên file cũ không có nghĩa ProcessPaymentConsumer không dùng nó.

`HandleAsync` chạy trong `IUnitOfWork.ExecuteAsync`, gọi [PaymentCheckoutService.CreateInsideTransactionAsync](src/PaymentService/PaymentService.Application/Services/PaymentCheckoutService.cs).

Checkout dùng factory:

```csharp
await factory.For(request.Method).SettleAsync(payment, request, ct);
```

| Phương thức | Processor | Tiền đi đâu? |
| --- | --- | --- |
| WALLET | WalletPaymentProcessor | Rider bị trừ; Driver và Platform nhận theo cấu hình chia; dùng domain settlement |
| CARD approved | CardPaymentProcessor | Không trừ ví Rider; Gateway account đối ứng, Driver/Platform nhận theo domain settlement |
| CARD declined | CardPaymentProcessor | Payment thất bại |
| CARD unknown | CardPaymentProcessor | Payment PENDING; chưa phát kết quả cuối để Trip giả định thành công/thất bại |

Code: [WalletPaymentProcessor](src/PaymentService/PaymentService.Application/Services/WalletPaymentProcessor.cs), [CardPaymentProcessor](src/PaymentService/PaymentService.Application/Services/CardPaymentProcessor.cs).

### 9.2. Outbox kết quả Payment được tạo ở đâu?

Trong `PaymentCommandProcessor.HandleAsync`:

```text
Checkout có kết quả
 → tạo PaymentSettled hoặc PaymentFailed
 → db.ProcessedMessages.Add(...)
 → db.OutboxMessages.Add(... Type, Payload, EventId ...)
 → UnitOfWork SaveChanges + commit
```

Payment, số dư, ledger, dấu xử lý message và Outbox kết quả nằm cùng transaction. [PaymentOutboxPublisher](src/PaymentService/PaymentService.Infrastructure/Messaging/PaymentOutboxPublisher.cs) mới là nơi Publish ra broker.

| Event | Queue Trip | Consumer |
| --- | --- | --- |
| PaymentSettled | trip.payment-settled | PaymentSettledConsumer |
| PaymentFailed | trip.payment-failed | PaymentFailedConsumer |

Hai consumer trong [PaymentResultConsumers.cs](src/TripService/TripService.Infrastructure/Messaging/PaymentResultConsumers.cs) gọi [TripPaymentResultHandler.HandleAsync](src/TripService/TripService.Application/Services/TripPaymentResultHandler.cs).

Handler kiểm tra đúng chuyến/payment/correlation trước khi lưu kết quả. Nhánh thành công chuyển Paid/Saga Completed; nhánh thất bại hợp lệ chuyển PaymentFailed/Saga Failed. TripClosed được ghi cùng thay đổi kết quả để đồng bộ giải phóng Driver.

### 9.3. Ai giải phóng Driver?

`TripOutboxPublisher` phát TripClosed → `matching.trip-closed` → `TripClosedConsumer.Consume` → `TripLifecycleHandler.HandleAsync` → repository Matching.

Handler kiểm tra lifecycle để tin cũ không giải phóng Driver của chuyến mới. Đây là bước bất đồng bộ: Trip Paid không có nghĩa Matching đã xử lý TripClosed ngay tại cùng thời điểm.

## 10. Bảng tra cứu nhanh tất cả message của luồng chính

| Message | Ai lưu Outbox? | Ai publish? | Queue nhận | Consumer / service nhận |
| --- | --- | --- | --- | --- |
| UserRegistered | Identity UserRepository.AddAsync | IdentityOutboxPublisher | payment.user-registered | Payment UserRegisteredConsumer |
| DriverRegistered | Identity UserRepository.AddAsync | IdentityOutboxPublisher | matching.driver-registered | Matching DriverRegisteredConsumer |
| QuoteRequested | TripAppService.CreateAsync → TripRepository | TripOutboxPublisher | matching.quote-requested | Matching QuoteRequestedConsumer |
| QuoteCalculated | QuoteRequestedConsumer → Mongo QuoteResults | QuoteOutboxPublisher | trip.quote-calculated | Trip QuoteCalculatedConsumer |
| QuoteFailed | QuoteRequestedConsumer → Mongo QuoteResults | QuoteOutboxPublisher | trip.quote-failed | Trip QuoteFailedConsumer |
| MatchRequested | TripAppService.RequestMatch → TripRepository | TripOutboxPublisher | matching.match-requested | Matching MatchRequestedConsumer |
| DriverMatched | MatchRequestedConsumer → Mongo MatchResults | MatchOutboxPublisher | trip.driver-matched | Trip DriverMatchedConsumer |
| MatchFailed | MatchRequestedConsumer → Mongo MatchResults | MatchOutboxPublisher | trip.match-failed | Trip MatchFailedConsumer |
| TripAccepted | TripAppService.AcceptOfferAsync | TripOutboxPublisher | matching.trip-accepted | Matching TripAcceptedConsumer |
| ProcessPayment | TripAppService.MarkDroppedOffAsync | TripOutboxPublisher | payment.process-payment | Payment ProcessPaymentConsumer |
| PaymentSettled | PaymentCommandProcessor.HandleAsync | PaymentOutboxPublisher | trip.payment-settled | Trip PaymentSettledConsumer |
| PaymentFailed | PaymentCommandProcessor.HandleAsync | PaymentOutboxPublisher | trip.payment-failed | Trip PaymentFailedConsumer |
| TripClosed | TripPaymentResultHandler | TripOutboxPublisher | matching.trip-closed | Matching TripClosedConsumer |

## 11. Chỗ nào nối loại message với đúng queue?

Ví dụ đăng ký Trip consumer:

```csharp
bus.AddConsumer<QuoteCalculatedConsumer>()
    .Endpoint(endpoint => endpoint.Name = QueueNames.TripQuoteCalculated);
```

Consumer khai báo:

```csharp
public sealed class QuoteCalculatedConsumer(TripQuoteResultHandler handler)
    : IConsumer<QuoteCalculated>
```

Hai đoạn kết hợp cho MassTransit biết:

```text
QuoteCalculatedConsumer xử lý QuoteCalculated
Endpoint của consumer dùng queue trip.quote-calculated
ConfigureEndpoints tạo receive topology tương ứng
Publish<QuoteCalculated> được broker route tới queue đã binding
```

Không có đoạn publisher gọi trực tiếp tên class consumer ở service khác. Tên message, tên publisher và tên queue là ba khái niệm khác nhau.

Các file cấu hình:

- [Trip DI](src/TripService/TripService.Infrastructure/DependencyInjection.cs).
- [Matching DI](src/MatchingService/MatchingService.Infrastructure/DependencyInjection.cs).
- [Payment DI](src/PaymentService/PaymentService.Infrastructure/DependencyInjection.cs).
- [MessagingExtensions](src/BuildingBlocks/SwiftRide.Messaging/MessagingExtensions.cs): RabbitMQ host, publisher confirm, retry, durable, ConfigureEndpoints.
- [QueueNames](src/BuildingBlocks/SwiftRide.Contracts/Events/QueueNames.cs): chuỗi tên queue.

MassTransit ACK khi pipeline consumer hoàn tất thành công. ACK đó không phải một event nghiệp vụ gửi ngược cho service phát. QuoteCalculated/PaymentSettled là **kết quả nghiệp vụ mới**, khác với ACK vận chuyển.

## 12. Các nhánh phụ cần biết khi đọc sơ đồ

### Hủy chuyến / quá hạn Quoted

`POST /trips/{id}/cancel` → TripAppService.CancelAsync → State Pattern Cancel → lưu state/history. Phạm vi Rider hủy hiện tại: Requested, Quoted, FindingDriver; hủy lặp hợp lệ không thêm history lần nữa.

QuoteExpiryWorker xử lý Quoted hết hạn trong DB. Không cần một queue Cancel riêng cho bước này. Kết quả quote/match đến sau phải được handler kiểm tra để không khôi phục chuyến.

### Driver từ chối

`POST /trips/{id}/driver-reject` → RejectOfferAsync → đánh dấu offer bị từ chối. Nếu còn lượt thì RequestMatch phát MatchRequested mới, AttemptNo tăng và loại các Driver đã thử; hết lượt thì Failed.

### Payment timeout

PaymentSagaTimeoutScheduler → lưu ProcessPaymentTimedOut vào Trip Outbox → TripOutboxPublisher → queue `trip.process-payment-timed-out` → ProcessPaymentTimedOutConsumer.

Nếu Saga còn phù hợp thì chuyển PaymentUncertain. PaymentSagaReconciler gọi HTTP Payment để đối soát. Timeout không xóa lệnh ProcessPayment còn chờ và không tự refund.

### Refund sau khi đã thanh toán

```text
POST /trips/{id}/refund-approval (Admin)
 → TripRefundCoordinator.ApproveAsync
 → RefundPending + Saga Compensating + Outbox RefundPayment
 → TripOutboxPublisher
 → payment.refund-payment
 → Payment RefundPaymentConsumer → RefundAppService
 → refund + processed message + Payment Outbox kết quả
 → PaymentOutboxPublisher
 → trip.payment-refunded / trip.payment-refund-failed
 → Trip result consumer → TripRefundResultHandler
 → Refunded / RefundNeedsAttention
```

Refund không phải bước bắt buộc của chuyến thành công; chỉ chạy khi yêu cầu được duyệt hợp lệ.

## 13. Thứ tự mở code để tự lần theo

1. `TripController.Create` → `TripAppService.CreateAsync`.
2. `TripRepository.AddOutboxEvent` → `TripOutboxPublisher.DispatchAsync`.
3. Matching DI → `QuoteRequestedConsumer.Consume` → `QuoteAppService.CalculateAsync`.
4. `QuoteResultDocument` → `QuoteOutboxPublisher`.
5. Trip DI → `QuoteCalculatedConsumer` → `TripQuoteResultHandler.HandleAsync`.
6. `TripAppService.ConfirmAsync` → `PaymentClient.GetRiderBalanceAsync` → `RequestMatch`.
7. `MatchRequestedConsumer` → `MatchAppService` → `MatchOutboxPublisher` → `TripMatchResultHandler`.
8. `AcceptOfferAsync` → TripAccepted → `TripLifecycleHandler`.
9. `MarkDroppedOffAsync` → ProcessPayment → `ProcessPaymentConsumer` → `PaymentCommandProcessor`.
10. `PaymentCheckoutService` → factory/processor → Payment Outbox → `PaymentOutboxPublisher`.
11. `TripPaymentResultHandler` → TripClosed → Matching `TripLifecycleHandler`.

Khi debug, luôn giữ cùng TripId. EventId định danh từng tin; CausationId giúp lần ngược tin nào sinh ra kết quả; CorrelationId liên kết các tin cùng workflow. Xem thêm [tài liệu lỗi và khôi phục](XU-LY-LOI-GIUA-CAC-SERVICE.md) khi một mũi tên trong sơ đồ bị gián đoạn.
