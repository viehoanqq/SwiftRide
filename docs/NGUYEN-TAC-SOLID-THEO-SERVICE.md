# Các Nguyên tắc SOLID Áp dụng Trong Đồ án SwiftRide (Theo Từng Service)

> **Tài liệu đối chiếu trực tiếp mã nguồn hiện tại** trên toàn bộ hệ thống (`BuildingBlocks`, `ApiGateway`, `IdentityService`, `MatchingService`, `TripService`, `PaymentService`).
> Mọi tên file, interface, class và phương thức dưới đây đều tồn tại thật trong codebase để phục vụ bảo vệ & vấn đáp đồ án.

---

## Mục lục

1. [Tổng quan nhanh 5 nguyên tắc SOLID & Bản đồ toàn hệ thống](#1-tổng-quan-nhanh-5-nguyên-tắc-solid--bản-đồ-toàn-hệ-thống)
2. [`BuildingBlocks` & `ApiGateway` (`:5000`)](#2-buildingblocks--apigateway-5000)
3. [`IdentityService` (`:5004`)](#3-identityservice-5004)
4. [`MatchingService` (`:5002`)](#4-matchingservice-5002)
5. [`TripService` (`:5001`)](#5-tripservice-5001)
6. [`PaymentService` (`:5003`)](#6-paymentservice-5003)
7. [Câu hỏi vấn đáp thực tế về SOLID (kèm các ngoại lệ có chủ đích)](#7-câu-hỏi-vấn-đáp-thực-tế-về-solid-kèm-các-ngoại-lệ-có-chủ-đích)

---

## 1. Tổng quan nhanh 5 nguyên tắc SOLID & Bản đồ toàn hệ thống

- **S — Single Responsibility Principle (SRP):** Mỗi lớp/module chỉ có 1 lý do để thay đổi (tách riêng Controller, AppService, Domain Rule/State, Repository, Outbox Worker, Middleware).
- **O — Open/Closed Principle (OCP):** Mở cho mở rộng, đóng cho sửa đổi (thêm chiến lược giá, phương thức thanh toán, trạng thái chuyến đi, hoặc lỗi nghiệp vụ mà không sửa code lõi).
- **L — Liskov Substitution Principle (LSP):** Lớp con hoặc implementation có thể thay thế hoàn toàn lớp cha/interface mà không làm sai lệch hợp đồng hành vi.
- **I — Interface Segregation Principle (ISP):** Chia nhỏ interface theo đúng nhu cầu của bên gọi, không ép client phụ thuộc hàm không dùng tới.
- **D — Dependency Inversion Principle (DIP):** Tầng nghiệp vụ (`*.Application`) phụ thuộc vào abstraction/interface thay vì hạ tầng cụ thể (`EF Core`, `MongoDB`, `Npgsql`, `HttpClient`, `BCrypt`).

| Thành phần | Điểm nhấn S (SRP) | Điểm nhấn O (OCP) | Điểm nhấn L (LSP) | Điểm nhấn I (ISP) | Điểm nhấn D (DIP) |
|---|---|---|---|---|---|
| **`BuildingBlocks` & `ApiGateway`** | Tách `Contracts` (0 NuGet) khỏi `Messaging`; tách từng filter/middleware | Extension Methods mở rộng bus & JWT cho từng service | `IFilter<T>` của MassTransit thay thế đồng nhất mọi event | Tách `Contracts` thuần khỏi `Messaging` nặng hạ tầng | Filter chỉ phụ thuộc `IIntegrationEvent` |
| **`IdentityService`** | Tách `AuthAppService`, `PasswordHasher`, `JwtTokenService`, `AdminBootstrapper`, `IdentityOutboxPublisher` | `AppException` hierarchy cho `ExceptionMiddleware` | Mọi lớp con `AppException` thay thế nhau trong `catch (AppException)` | 3 interface riêng: `IUserRepository`, `IPasswordHasher`, `ITokenService`; tách `UserRegistered` & `DriverRegistered` | `AuthAppService` chỉ nhận 3 interface, không dính `UserDbContext` hay `BCrypt` |
| **`MatchingService`** | Tách `QuoteAppService`, `MatchAppService`, `TripLifecycleHandler`, `PricingStrategySelector`, `PricingCalculator` | **Strategy Pattern** `IPricingStrategy` (`Standard`, `Surge`, `Promo`) | Mọi `IPricingStrategy` đảm bảo kết quả `>= 0` & validate giống nhau | Tách `IDriverRepository` khỏi `IPricingStrategySelector`; `Matching` chỉ nhận `DriverRegistered` | `QuoteAppService` / `MatchAppService` chỉ nhận interfaces, không dính `MongoContext` |
| **`TripService`** | Tách `TripAppService`, `TripPaymentResultHandler`, `TripRefundCoordinator`, `TripRefundResultHandler`, `PaymentSagaTransitions` | **State Pattern** 16 lớp con `TripState` | 16 `TripState` con thay thế qua đa hình `CurrentState`; `ServiceAuthorizationHandler` kế thừa `DelegatingHandler` | `ITripDriverWorkflow` tách riêng API tài xế cho `DriverMeController`; `IPaymentClient` chỉ còn 3 hàm `GET` | `TripAppService` & Saga Handlers nhận `ITripRepository`, `IPaymentSagaRepository`, `IPaymentClient` |
| **`PaymentService`** | Tách `PaymentCheckoutService`, `RefundAppService`, `WalletAppService`, `WalletCreditService`, `PaymentSettlement`, `UnitOfWork` | **Factory + Strategy** `PaymentMethodProcessorFactory` + `IPaymentMethodProcessor` | `WalletPaymentProcessor` & `CardPaymentProcessor` thay thế đồng nhất; `FakeCardAuthorizationGateway` thay được bằng cổng thẻ thật | Chia nhỏ `IWalletAppService`, `IPaymentAppService`, `IRefundAppService`, 5 repository interfaces & `IUnitOfWork` | `Application` không biết `PayDbContext`/`Npgsql`; DI gắn theo môi trường (`Development`/`Testing`) |

---

## 2. `BuildingBlocks` & `ApiGateway` (`:5000`)

### S — Single Responsibility
- **Tách đôi `BuildingBlocks`:**
  - `src/BuildingBlocks/SwiftRide.Contracts`: chỉ chứa hợp đồng giao tiếp thuần C# (`IIntegrationEvent`, `QueueNames.cs`, `QuoteEvents.cs`, `PaymentSagaEvents.cs`, `PaymentContracts.cs`) — **0 NuGet dependencies**.
  - `src/BuildingBlocks/SwiftRide.Messaging`: tách thành các lớp nhỏ, mỗi lớp 1 trách nhiệm:
    - [JwtAuthenticationExtensions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/JwtAuthenticationExtensions.cs): cấu hình JWT Bearer + fail-fast key + chuẩn JSON `401`/`403`.
    - [MessagingExtensions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/MessagingExtensions.cs): cấu hình MassTransit RabbitMQ / InMemory + Retry.
    - [CorrelationLoggingMiddleware.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/CorrelationLoggingMiddleware.cs): sinh/đọc `X-Correlation-Id` và ghi HTTP log.
    - [IntegrationEventPublishFilter.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/IntegrationEventPublishFilter.cs) & [IntegrationEventConsumeFilter.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/IntegrationEventConsumeFilter.cs): log và gắn metadata cho chiều phát/nhận RabbitMQ.
    - [DotEnvLoader.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Messaging/DotEnvLoader.cs): chỉ làm nhiệm vụ nạp file `.env`.
- **Trong `ApiGateway`:** [Program.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/ApiGateway/Program.cs) làm reverse proxy YARP + chặn biên `INTERNAL_ENDPOINT_ONLY`; [HealthController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/ApiGateway/Controllers/HealthController.cs) gộp `/health`; [LogsController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/ApiGateway/Controllers/LogsController.cs) gộp `/logs`.

### O — Open/Closed
- `MessagingExtensions.AddSwiftRideMessaging(services, configuration, environment, configureConsumers, configureEndpoints)` đóng gói sẵn Retry/Durable/Filter và cho phép từng service truyền callback `configureConsumers` để mở rộng consumer riêng mà không sửa `SwiftRide.Messaging`.
- `JwtAuthenticationExtensions.AddSwiftRideJwtAuthentication(...)` cung cấp base JWT dùng chung; mỗi service tự nối file `*Security.cs` riêng để thêm Authorization Policy mà không chạm code `BuildingBlocks`.

### I — Interface Segregation
- Tách riêng `SwiftRide.Contracts` khỏi `SwiftRide.Messaging`: nhờ vậy tầng `*.Application` của 4 service chỉ tham chiếu `SwiftRide.Contracts` để dùng event/DTO mà **không bị kéo theo** RabbitMQ, MassTransit hay ASP.NET Core HTTP.

### D — Dependency Inversion
- `IntegrationEventPublishFilter<T>` và `IntegrationEventConsumeFilter<T>` kiểm tra qua interface `IIntegrationEvent` (`context.Message is not IIntegrationEvent message`) để đọc `EventId`, `CorrelationId`, `CausationId` mà không phụ thuộc từng event class cụ thể.

---

## 3. `IdentityService` (`:5004`)

### S — Single Responsibility
Mỗi công việc xác thực, lưu trữ và bảo mật được tách thành 1 class độc lập:
- [AuthController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Api/Controllers/AuthController.cs): nhận HTTP `/auth/*`, lấy claim `"sub"`, trả HTTP status code (`201`/`200`/`401`).
- [AuthAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Application/Services/AuthAppService.cs): validate input đăng ký/đăng nhập, kiểm tra trùng SĐT, chặn tự đăng ký `Admin`, kiểm tra `IsActive`.
- [PasswordHasher.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Infrastructure/Auth/PasswordHasher.cs): chỉ đóng gói thuật toán BCrypt (`workFactor: 11`).
- [JwtTokenService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Infrastructure/Auth/JwtTokenService.cs): chỉ tạo và ký User JWT.
- [UserRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Infrastructure/Repositories/UserRepository.cs): lưu `User` cùng Outbox `UserRegistered` / `DriverRegistered` trong 1 transaction.
- [AdminBootstrapper.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Infrastructure/Persistence/AdminBootstrapper.cs): chỉ quản lý cấp/vô hiệu hóa tài khoản Admin lúc khởi động.
- [IdentityOutboxPublisher.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Infrastructure/Outbox/IdentityOutboxPublisher.cs): worker nền đẩy outbox ra RabbitMQ.
- [ExceptionMiddleware.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Api/Middleware/ExceptionMiddleware.cs): chỉ bắt exception toàn cục và dịch sang JSON lỗi chuẩn (`409 PHONE_ALREADY_EXISTS`, `500 INTERNAL_ERROR`...).

### O — Open/Closed & L — Liskov Substitution
- **OCP + LSP ở hệ thống Exception:** Trong `src/IdentityService/IdentityService.Application/Exceptions/AppExceptions.cs`, các exception như `ValidationException`, `UnauthorizedException`, `ForbiddenException`, `ConflictException`, `NotFoundException` cùng kế thừa lớp cha `AppException(statusCode, code, message)`. Khi cần thêm lỗi nghiệp vụ mới chỉ cần tạo lớp con kế thừa `AppException` (**Open/Closed**); trong `ExceptionMiddleware.cs`, mọi lớp con đều thay thế hoàn toàn `AppException` tại một nhánh `catch (AppException ex)` duy nhất để ghi đúng `ex.StatusCode` và `ex.Code` (**Liskov Substitution**).
- **OCP ở Security:** [IdentitySecurity.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Api/Security/IdentitySecurity.cs) gọi `AddSwiftRideJwtAuthentication(configuration)` và mở rộng phần `AddAuthorization()`.

### I — Interface Segregation
- Các port trong `IdentityService.Application/Interfaces` được tách nhỏ thành 3 interface tối giản:
  - [IUserRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Application/Interfaces/IUserRepository.cs) (`PhoneExistsAsync`, `AddAsync`, `GetByPhoneAsync`, `GetByIdAsync`)
  - [IPasswordHasher.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Application/Interfaces/IPasswordHasher.cs) (`Hash`, `Verify`)
  - [ITokenService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Application/Interfaces/ITokenService.cs) (`CreateToken`)
  - Ví dụ: `AdminBootstrapper.ProvisionAsync` chỉ cần `IPasswordHasher`, không bị ép phụ thuộc vào `ITokenService`.
- **ISP ở cấp Integration Event:** Khi đăng ký, `UserRepository.AddAsync` phát tách riêng `UserRegistered` (gửi sang `PaymentService` để tạo ví cho cả Rider/Driver) và `DriverRegistered` (chỉ phát khi là `Driver` sang `MatchingService`) — `MatchingService` không phải nhận hay lọc event của Rider.

### D — Dependency Inversion
- `AuthAppService` nhận 3 abstraction `(IUserRepository users, IPasswordHasher passwordHasher, ITokenService tokenService)` của tầng `Application`, không biết gì về EF Core (`UserDbContext`), `BCrypt.Net`, hay `System.IdentityModel.Tokens.Jwt`.
- Việc nối implementation nằm ở [IdentityService/DependencyInjection.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/IdentityService/IdentityService.Infrastructure/DependencyInjection.cs).

---

## 4. `MatchingService` (`:5002`)

### S — Single Responsibility
Mỗi nghiệp vụ và lớp xử lý được tách rõ:
- [QuoteAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Application/Services/QuoteAppService.cs): kiểm tra tọa độ, xử lý `PromoCode`, check bán kính `5 km` và gọi tính giá.
- [MatchAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Application/Services/MatchAppService.cs): tìm tài xế `Available` gần nhất (loại trừ `ExcludeDriverIds`).
- [TripLifecycleHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Application/Services/TripLifecycleHandler.cs): cập nhật tài xế `Busy` khi `TripAccepted` và giải phóng `Available` khi `TripClosed`.
- [DriverAvailabilityController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Api/Controllers/DriverAvailabilityController.cs): API cho tài xế bật `online` / tắt `offline` / xem `/availability/me`.
- [PricingStrategySelector.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Application/Services/PricingStrategySelector.cs): chỉ làm nhiệm vụ chọn `IPricingStrategy` theo `PricingParameters`.
- [PricingCalculator.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Domain/Pricing/PricingCalculator.cs): chỉ chứa hàm kiểm tra biên tham số và công thức tính cước thuần.
- `QuoteRequestedConsumer.cs` / `MatchRequestedConsumer.cs` / `QuoteOutboxPublisher.cs` / `MatchOutboxPublisher.cs`: tách riêng consumer nhận lệnh & worker đẩy kết quả outbox MongoDB.

### O — Open/Closed
- **Strategy Pattern ở `MatchingService.Domain/Pricing`:**
  - Interface [IPricingStrategy.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Domain/Pricing/IPricingStrategy.cs) định nghĩa `string Name` và `decimal Calculate(...)`.
  - 3 chiến lược hiện tại tách luật riêng biệt:
    - [StandardPricing.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Domain/Pricing/StandardPricing.cs): bỏ qua `S` và `Eta` (`applySurge: false, applyPromo: false`).
    - [SurgePricing.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Domain/Pricing/SurgePricing.cs): áp dụng `S` giờ cao điểm, bỏ qua giảm giá (`applySurge: true, applyPromo: false`).
    - [PromoPricing.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Domain/Pricing/PromoPricing.cs): áp dụng `Eta` trên giá chuẩn, bỏ qua `S` (`applySurge: false, applyPromo: true`).
  - Khi muốn thêm chính sách giá mới (vd `NightPricing`), chỉ cần tạo class mới cài đặt `IPricingStrategy`, đăng ký DI ở `Program.cs` và thêm điều kiện trong `PricingStrategySelector` — **không sửa `QuoteAppService.CalculateAsync`**.

### L — Liskov Substitution
- Ngay trong [IPricingStrategy.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Domain/Pricing/IPricingStrategy.cs#L7) có ghi chú tường minh hợp đồng LSP: `// Hợp đồng: kết quả luôn >= 0 (LSP)`.
- Bất kỳ chiến lược nào trả về từ `IPricingStrategySelector.Select(effectiveParameters)` đều tuân thủ cùng một hành vi kiểm tra đầu vào (`ArgumentNullException`, `ArgumentOutOfRangeException`, `ArgumentException`) và luôn trả về số tiền `>= 0`, giúp `QuoteAppService` gọi `strategy.Calculate(...)` an toàn mà không cần biết mình đang giữ chiến lược nào.

### I — Interface Segregation
- Chia tách riêng [IDriverRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Application/Interfaces/IDriverRepository.cs) và [IPricingStrategySelector.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/MatchingService/MatchingService.Application/Interfaces/IPricingStrategySelector.cs):
  - `MatchAppService` và `TripLifecycleHandler` chỉ inject `IDriverRepository`.
  - `QuoteAppService` chỉ inject `IDriverRepository` + `IPricingStrategySelector`.

### D — Dependency Inversion
- Các service ở `MatchingService.Application` (`QuoteAppService`, `MatchAppService`, `TripLifecycleHandler`) và `DriverAvailabilityController` đều chỉ phụ thuộc `IDriverRepository` và `IPricingStrategySelector` (nằm ở `Application`), không phụ thuộc trực tiếp `MongoContext` hay `IMongoCollection<DriverDocument>` (cài đặt tại `DriverRepository` trong `Infrastructure`).

---

## 5. `TripService` (`:5001`)

### S — Single Responsibility
`TripService` chia rất rõ trách nhiệm giữa vòng đời chuyến đi, điều phối Saga, đối soát và giao tiếp ra ngoài:
- [TripAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Services/TripAppService.cs): luồng nghiệp vụ Rider (`CreateAsync`, `ConfirmAsync`, `CancelAsync`, `GetByIdAsync`, `GetCurrentAsync`) và Driver (`GetOffersAsync`, `AcceptOfferAsync`, `RejectOfferAsync`, `MarkEnRouteAsync`, `MarkPickedUpAsync`, `MarkDroppedOffAsync`).
- [TripPaymentResultHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Services/TripPaymentResultHandler.cs): nhận kết quả thu tiền `PaymentSettled`/`PaymentFailed`, check trùng & phát `TripClosed`.
- [TripRefundCoordinator.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/TripRefundCoordinator.cs): kiểm chứng kép thanh toán và phát lệnh bồi thường `RefundPayment`.
- [TripRefundResultHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/TripRefundResultHandler.cs): nhận `PaymentRefunded`/`PaymentRefundFailed` và cập nhật Saga + Trip.
- [PaymentSagaTransitions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/PaymentSagaTransitions.cs): bảng chuyển trạng thái thuần túy của Saga (không có DB/I/O).
- [PaymentSagaTimeoutScheduler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Sagas/PaymentSagaTimeoutScheduler.cs) & [PaymentSagaReconciler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Sagas/PaymentSagaReconciler.cs): tách riêng worker đánh dấu quá hạn (`5s`) và worker đối soát HTTP (`15s`).
- [PaymentClient.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Clients/PaymentClient.cs) & [ServiceAuthorizationHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Clients/ServiceAuthorizationHandler.cs): tách riêng client đọc dữ liệu HTTP với handler tự ký Service JWT (`payments:read`).

### O — Open/Closed
- **State Pattern ở [TripState.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Domain/States/TripState.cs) & 16 lớp trạng thái con (`src/TripService/TripService.Domain/States/`):**
  - Thay vì dùng `switch/case` dài hàng trăm dòng trong `Trip.cs`, mỗi trạng thái (`RequestedState`, `QuotedState`, `FindingDriverState`, `DriverOfferedState`, `DriverAcceptedState`, `EnRouteState`, `PickedUpState`, `DroppedOffState`, `PaymentPendingState`, `PaidState`, `PaymentFailedState`, `RefundPendingState`, `RefundedState`, `RefundNeedsAttentionState`, `CancelledState`, `FailedState`) là 1 lớp riêng.
  - Khi bổ sung trạng thái mới (như đợt thêm Saga Refund với `RefundPendingState`, `RefundedState`, `RefundNeedsAttentionState`), chỉ cần thêm lớp State mới và `override` các chuyển đổi cho phép mà không sửa code các trạng thái khác.

### L — Liskov Substitution
- **Đa hình trên `TripState`:** Trong [Trip.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Domain/Entities/Trip.cs#L24), thuộc tính `CurrentState => TripState.FromStatus(Status)` trả về lớp cha trừu tượng `TripState`. Mọi phương thức trên `Trip` (`MarkQuoted`, `Confirm`, `AcceptOffer`, `MarkPaid`, `MarkRefundPending`, `Cancel`...) chỉ gọi lên `CurrentState` và kỳ vọng mọi lớp State con đều tuân thủ cùng hợp đồng: chuyển trạng thái hợp lệ qua `trip.TransitionTo(...)` hoặc ném `InvalidTripStateException`.
- **Pipeline `HttpMessageHandler`:** `ServiceAuthorizationHandler` kế thừa `DelegatingHandler` (lớp chuẩn của .NET) nên cắm thẳng vào `HttpClient` pipeline của `PaymentClient` mà `PaymentClient` không cần sửa logic gọi HTTP.

### I — Interface Segregation
- **Tách riêng `ITripDriverWorkflow` cho Controller của tài xế:**
  - [DriverMeController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Api/Controllers/DriverMeController.cs) chỉ inject `ITripDriverWorkflow` (`GetOffersAsync`, `GetCurrentTripAsync`, `AcceptOfferAsync`, `RejectOfferAsync`, `MarkEnRouteAsync`, `MarkPickedUpAsync`, `MarkDroppedOffAsync`), nên không nhìn thấy các hàm của Rider (`CreateAsync`, `ConfirmAsync`, `CancelAsync`).
- **Chia nhỏ các Ports theo đúng nhu cầu ở `TripService.Application`:**
  - [ITripRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Interfaces/ITripRepository.cs): truy vấn `Trip` + outbox + checkpoint.
  - [IPaymentSagaRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/IPaymentSagaRepository.cs): lưu trữ `PaymentSagaInstance`.
  - [IPaymentClient.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Interfaces/IPaymentClient.cs): chỉ gồm đúng 3 hàm `GET` cần thiết (`GetRiderBalanceAsync`, `GetByTripAsync`, `GetRefundByKeyAsync`) — đã loại bỏ hết các hàm ghi HTTP thừa trước đó.

### D — Dependency Inversion
- `TripAppService`, `TripRefundCoordinator`, `TripPaymentResultHandler`, `TripRefundResultHandler` ở tầng `Application` chỉ làm việc qua `ITripRepository`, `IPaymentSagaRepository`, `IPaymentClient`.
- Tầng `TripService.Infrastructure` ([DependencyInjection.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/DependencyInjection.cs)) gắn `TripRepository`, `PaymentSagaRepository` (EF Core SQL Server) và `AddHttpClient<IPaymentClient, PaymentClient>()` + `ServiceAuthorizationHandler`.

---

## 6. `PaymentService` (`:5003`)

### S — Single Responsibility
`PaymentService` tách tách biệt từng luồng nghiệp vụ tiền tệ và giao dịch:
- [PaymentCheckoutService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/PaymentCheckoutService.cs): validate yêu cầu thu tiền, khóa chống trùng `IdempotencyKey`/`TripId` và điều phối Factory.
- [RefundAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/RefundAppService.cs): kiểm tra `RefundReceipt`, khóa ví và điều phối hoàn tiền + gateway thẻ.
- [WalletAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/WalletAppService.cs): đọc số dư nhanh (`GetRiderBalanceAsync`) và đọc ví kèm sổ cái nhất quán (`GetMineAsync`).
- [WalletCreditService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/WalletCreditService.cs): xử lý riêng nghiệp vụ Admin điều chỉnh số dư ví kèm audit `wallet_credits`.
- [AccountRegistrationService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/AccountRegistrationService.cs): chỉ lo tạo ví ban đầu từ `UserRegistered`.
- [PaymentMethodProcessorFactory.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/PaymentMethodProcessorFactory.cs): chỉ ánh xạ `PaymentMethod` → `IPaymentMethodProcessor`.
- [WalletPaymentProcessor.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/WalletPaymentProcessor.cs) & [CardPaymentProcessor.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/CardPaymentProcessor.cs): xử lý riêng từng phương thức thanh toán.
- [PaymentSettlement.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Domain/Services/PaymentSettlement.cs) & [MoneyRules.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Domain/Rules/MoneyRules.cs): pure domain chia tiền `DriverRate` và ghi đủ 3 dòng sổ cái kép.
- [UnitOfWork.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Repositories/UnitOfWork.cs): quản lý transaction PostgreSQL (begin/save/commit/rollback).
- [PaymentOutboxPublisher.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/PaymentOutboxPublisher.cs): chỉ đọc & đẩy outbox `SKIP LOCKED`.

### O — Open/Closed
- **Factory + Strategy Pattern ([IPaymentMethodProcessor.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Interfaces/IPaymentMethodProcessor.cs), [PaymentMethodProcessorFactory.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/PaymentMethodProcessorFactory.cs)):**
  - Factory nhận `IEnumerable<IPaymentMethodProcessor>` từ DI container và dựng `Dictionary<PaymentMethod, IPaymentMethodProcessor>`.
  - Để thêm phương thức mới (ví dụ `MOMO` hoặc `BANK_TRANSFER`), chỉ cần tạo class mới implement `IPaymentMethodProcessor` và đăng ký DI trong `DependencyInjection.cs`; không cần sửa code trong `PaymentCheckoutService` hay `PaymentMethodProcessorFactory`.

### L — Liskov Substitution
- **Thay thế Strategy thanh toán:** Cả `WalletPaymentProcessor` (`PaymentMethod.WALLET`) và `CardPaymentProcessor` (`PaymentMethod.CARD`) đều thay thế lẫn nhau minh bạch qua `IPaymentMethodProcessor.SettleAsync(payment, request, ct)` bên trong `PaymentCheckoutService.CreateInsideTransactionAsync`: không tự mở transaction riêng (tôn trọng `UnitOfWork` ngoài), cập nhật `Payment.Status` chuẩn (`Succeeded`/`Failed`/`Pending`) và giữ bất biến sổ cái kép.
- **Thay thế cổng thanh toán thẻ:** `FakeCardAuthorizationGateway` cài đặt [ICardAuthorizationGateway.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Interfaces/ICardAuthorizationGateway.cs). Nếu thay bằng cổng thẻ thật (Stripe/VNPay) theo đúng hợp đồng idempotent của interface này, `CardPaymentProcessor` và `RefundAppService` chạy tiếp mà không phải thay đổi logic.

### I — Interface Segregation
`PaymentService` áp dụng ISP rất triệt để ở cả tầng **Application Services** lẫn **Repositories**:
- **Tách interface theo từng nhóm tính năng API:**
  - [IPaymentAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Interfaces/IPaymentAppService.cs) (chỉ dùng cho [PaymentsController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Api/Controllers/PaymentsController.cs))
  - [IWalletAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Interfaces/IWalletAppService.cs) (chỉ dùng cho [WalletsController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Api/Controllers/WalletsController.cs) và `InternalWalletsController`)
  - `IPaymentCheckoutService` (tách riêng `CreateAsync` / `CreateInsideTransactionAsync` để `ProcessPaymentConsumer` và `RideCompletedConsumer` chạy chung transaction)
  - `IRefundAppService` (tách riêng luồng hoàn tiền)
- **Tách 7 interface hạ tầng nhỏ trong `PaymentService.Application/Interfaces`:** `IAccountRepository`, `IPaymentRepository`, `ILedgerRepository`, `IRefundRepository`, `IWalletCreditRepository`, `IUnitOfWork`, `ICardAuthorizationGateway` — mỗi service/consumer chỉ inject đúng interface mình dùng (vd `WalletsController` chỉ nhận `IWalletAppService` + `IWalletCreditRepository`).

### D — Dependency Inversion
- Tầng `PaymentService.Application` hoàn toàn độc lập với PostgreSQL (`PayDbContext`, `Npgsql`) — tất cả đi qua `IUnitOfWork` và các Repository interface.
- Trong [PaymentService/DependencyInjection.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/DependencyInjection.cs#L34-L43), tầng `Infrastructure` đăng ký implementation cụ thể, thậm chí kiểm soát binding theo môi trường: chỉ đăng ký `FakeCardAuthorizationGateway` và `CardPaymentProcessor` khi `Development` hoặc `Testing`, còn môi trường khác chỉ có `WalletPaymentProcessor`.

---

## 7. Câu hỏi vấn đáp thực tế về SOLID (kèm các ngoại lệ có chủ đích)

1. **Hỏi: Vì sao một số Controller vẫn inject trực tiếp `AppService` class cụ thể (ví dụ `AuthController(AuthAppService)`, `TripsController(TripAppService, ITripDriverWorkflow, TripRefundCoordinator)`, `WalletCreditsController(WalletCreditService, IWalletCreditRepository)`) mà không bọc tất cả qua Interface?**
   - **Đáp:** Trong Clean Architecture, không nhất thiết tạo interface "1-1 cho có" khi lớp `*.Api` gọi vào 1 Use-Case cụ thể không có đa hình (`AuthAppService`, `TripRefundCoordinator`, `WalletCreditService`). Nhóm tập trung đặt Interface đúng chỗ cần đảo chiều phụ thuộc hoặc đa hình thực sự:
     - Toàn bộ ranh giới `*.Application` → `*.Infrastructure` (Repositories, `IUnitOfWork`, `IPasswordHasher`, `ITokenService`, `IPaymentClient`, `ICardAuthorizationGateway`).
     - Các điểm mở rộng hành vi (`IPricingStrategy`, `IPricingStrategySelector`, `IPaymentMethodProcessor`, `IPaymentMethodProcessorFactory`, `ITripDriverWorkflow`).

2. **Hỏi: Vì sao `PaymentSettlement` và `PricingCalculator` được viết dưới dạng `static class` thay vì interface để inject qua DI?**
   - **Đáp:** Cả hai đều là **Pure Domain Logic** (không có state, không gọi DB, không gọi mạng). Viết hàm thuần giúp test trực tiếp cực nhanh không cần mock và tránh phụ thuộc I/O lọt vào tầng Domain.

3. **Hỏi: Trong đồ án, chỗ nào thể hiện rõ nhất từng chữ cái S-O-L-I-D để nêu làm ví dụ khi thuyết trình?**
   - **S (SRP):** Tách Outbox Worker (`TripOutboxPublisher`, `PaymentOutboxPublisher`, `IdentityOutboxPublisher`) ra khỏi Business AppService, và tách Saga (`TripRefundCoordinator`, `TripPaymentResultHandler`, `PaymentSagaReconciler`) khỏi `TripAppService`.
   - **O (OCP):** `PaymentMethodProcessorFactory` + `IPaymentMethodProcessor` (PaymentService) và `IPricingStrategy` (MatchingService) và `TripState` (TripService).
   - **L (LSP):** `Trip.CurrentState` gọi đa hình trên 16 `TripState` con; `IPricingStrategy` giữ hợp đồng kết quả `>= 0`; `WalletPaymentProcessor` & `CardPaymentProcessor` thay thế đồng nhất qua `IPaymentMethodProcessor`.
   - **I (ISP):** `DriverMeController` chỉ dùng `ITripDriverWorkflow` (không dính API của Rider); tách `SwiftRide.Contracts` khỏi `SwiftRide.Messaging`; tách `UserRegistered` & `DriverRegistered`.
   - **D (DIP):** `*.Application` không bao giờ `using Microsoft.EntityFrameworkCore` hay `MongoDB.Driver` hay `Npgsql`; mọi phụ thuộc hạ tầng đi qua Interface do `*.Application` định nghĩa và `*.Infrastructure` cài đặt.
