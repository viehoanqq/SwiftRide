# Luồng Refund (Hoàn tiền) Chi Tiết — SwiftRide

> **Tài liệu đối chiếu 100% mã nguồn hiện tại** trên cả 3 thành phần: `ApiGateway`, `TripService` (Orchestrator), `PaymentService` (Executor) và `Frontend Admin`.
> Mô tả đầy đủ từ thao tác bấm nút của Admin, cơ chế xác minh kép, Saga + Outbox + RabbitMQ, double advisory lock trong PostgreSQL, đảo sổ cái kép, xử lý lỗi `REFUND_INSUFFICIENT_FUNDS`, tới đối soát timeout và endpoint nội bộ.

---

## Mục lục

1. [Tổng quan kiến trúc & 2 đường Refund trong codebase](#1-tổng-quan-kiến-trúc--2-đường-refund-trong-codebase)
2. [Sơ đồ tuần tự End-to-End (Saga Refund)](#2-sơ-đồ-tuần-tự-end-to-end-saga-refund)
3. [Bước 1 — Admin kích hoạt từ Frontend / HTTP qua ApiGateway](#3-bước-1--admin-kích-hoạt-từ-frontend--http-qua-apigateway)
4. [Bước 2 — `TripRefundCoordinator`: Xác minh kép & phát lệnh `RefundPayment`](#4-bước-2--triprefundcoordinator-xác-minh-kép--phát-lệnh-refundpayment)
5. [Bước 3 — `RefundPaymentConsumer`: Nhận lệnh, xử lý lỗi & tách Transaction](#5-bước-3--refundpaymentconsumer-nhận-lệnh-xử-lý-lỗi--tách-transaction)
6. [Bước 4 — `RefundAppService`, `RefundRepository` & `PaymentSettlement`: Khóa, Sổ cái & Thẻ](#6-bước-4--refundappservice-refundrepository--paymentsettlement-khóa-sổ-cái--thẻ)
7. [Bước 5 — `TripRefundResultHandler`: Nhận kết quả `PaymentRefunded` / `PaymentRefundFailed`](#7-bước-5--triprefundresulthandler-nhận-kết-quả-paymentrefunded--paymentrefundfailed)
8. [Bước 6 — Timeout & Đối soát chủ động (`PaymentSagaTimeoutScheduler` + `PaymentSagaReconciler`)](#8-bước-6--timeout--đối-soát-chủ-động-paymentsagatimeoutscheduler--paymentsagareconciler)
9. [Đường nội bộ trực tiếp `POST /payments/{id}/refund` & Ma trận lỗi HTTP](#9-đường-nội-bộ-trực-tiếp-post-paymentsidrefund--ma-trận-lỗi-http)
10. [Bảng tổng hợp DB, Khóa đồng thời, Hàng đợi & File mã nguồn](#10-bảng-tổng-hợp-db-khóa-đồng-thời-hàng-đợi--file-mã-nguồn)

---

## 1. Tổng quan kiến trúc & 2 đường Refund trong codebase

### Nguyên tắc nghiệp vụ cốt lõi
- **Không có bước Hold/Capture trước chuyến:** Khi Rider xác nhận phương thức thanh toán (`WALLET` hoặc `CARD`), tiền **chưa bị trừ**. Tiền chỉ bị thu sau khi tài xế bấm `/dropoff` (Trip phát `ProcessPayment`). Do đó mọi trường hợp hủy chuyến trước `dropoff` không phát sinh giao dịch thu và **không đi qua luồng Refund**.
- **Chỉ hoàn tiền khi đã thu thành công:** Chỉ chuyến đi có `TripStatus == Paid` (hoặc `RefundNeedsAttention` cần thử lại) và bản ghi bên `PaymentService` đang thực sự ở `PaymentState.SUCCEEDED` mới được duyệt hoàn tiền.
- **Mỗi chuyến chỉ có tối đa 1 lệnh bồi thường (One Compensation per Trip):** Dùng chung 1 khóa idempotency cố định sinh bởi `PaymentProtocol.TripRefundKey(tripId)` = `"trip:{tripId:D}:refund:v1"`. Dù Admin bấm duyệt lại sau khi xử lý lỗi `REFUND_INSUFFICIENT_FUNDS`, vẫn tái sử dụng đúng key này.

### Hai đường tồn tại trong mã nguồn hiện tại

| Đường | Endpoint / Entry Point | Ai được gọi | Vai trò hiện tại |
|---|---|---|---|
| **1. Luồng chính thức (Admin + Saga Bất đồng bộ)** | `POST /trips/{id}/refund-approval` ([TripController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Api/Controllers/TripController.cs#L137-L146)) | User JWT có `role = "Admin"` | Toàn bộ luồng vận hành thực tế: `AdminPage` → `TripService` (`TripRefundCoordinator`) → Outbox → RabbitMQ → `PaymentService` (`RefundPaymentConsumer` → `RefundAppService`) → Outbox → RabbitMQ → `TripService` (`TripRefundResultHandler`). |
| **2. API nội bộ trực tiếp ở PaymentService** | `POST /payments/{id}/refund` ([PaymentsController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Api/Controllers/PaymentsController.cs#L37-L44)) | Chỉ Service JWT (`sub = "trip-service"`, `scope = "payments:refund"`) | Được bảo vệ 2 lớp: `ApiGateway` chặn ngoài bằng `403 INTERNAL_ENDPOINT_ONLY`; `PaymentService` khóa policy `PaymentRefund`. Chủ yếu phục vụ test API/tích hợp (`PaymentReadApiTests`), không dùng ở runtime Saga. |

---

## 2. Sơ đồ tuần tự End-to-End (Saga Refund)

```mermaid
sequenceDiagram
    autonumber
    actor Admin as Quản trị viên (Admin)
    participant GW as ApiGateway (:5000)
    participant Trip as TripService (:5001)<br/>TripRefundCoordinator
    participant TripOut as TripOutboxPublisher
    participant MQ as RabbitMQ
    participant Pay as PaymentService (:5003)<br/>RefundPaymentConsumer
    participant PayApp as RefundAppService +<br/>PaymentSettlement
    participant PayOut as PaymentOutboxPublisher
    participant Handler as TripRefundResultHandler

    Admin->>GW: POST /trips/{tripId}/refund-approval<br/>(reasonCode, evidenceReference)
    GW->>Trip: YARP Forward (Bearer Admin JWT)
    Trip->>Pay: HTTP GET /payments/by-trip/{tripId}<br/>(Service JWT scope: payments:read)
    Pay-->>Trip: 200 OK (Payment SUCCEEDED, Amount, Method)
    Trip->>Trip: Transaction SQL Server:<br/>Saga → Compensating | Trip → RefundPending<br/>+ Outbox RefundPayment (key: trip:{id}:refund:v1)
    Trip-->>Admin: 200 OK { status: "RefundPending" }

    TripOut->>MQ: Publish RefundPayment → payment.refund-payment
    MQ->>Pay: Consume RefundPayment
    Pay->>Pay: UnitOfWork mở Transaction PostgreSQL<br/>Lock: refund-key:{key} & refund-payment:{pid}<br/>Check ProcessedMessages
    Pay->>PayApp: RefundInsideTransactionAsync(...)
    PayApp->>PayApp: Check RefundReceipt (idempotency)<br/>Lock 3 Accounts ORDER BY id FOR UPDATE<br/>PaymentSettlement.Refund (đảo 3 Charge entries gốc)<br/>Nếu CARD: FakeCardAuthorizationGateway.RefundAsync<br/>Insert RefundReceipt

    alt Hoàn tiền thành công
        Pay->>Pay: Lưu ProcessedMessages + Outbox PaymentRefunded<br/>Commit Transaction
        PayOut->>MQ: Publish PaymentRefunded → trip.payment-refunded
        MQ->>Handler: Consume PaymentRefunded
        Handler->>Handler: Verify SHA-256 + CausationId + Amount/Reason<br/>Saga → Compensated | Trip → Refunded<br/>Lưu ProcessedPaymentResults
    else Thất bại nghiệp vụ (VD: REFUND_INSUFFICIENT_FUNDS)
        Pay->>Pay: Rollback transaction trừ ví/ledger<br/>Mở transaction mới lưu ProcessedMessages + Outbox PaymentRefundFailed
        PayOut->>MQ: Publish PaymentRefundFailed → trip.payment-refund-failed
        MQ->>Handler: Consume PaymentRefundFailed
        Handler->>Handler: Saga → NeedsAttention (RefundFailureCode)<br/>Trip → RefundNeedsAttention<br/>Lưu ProcessedPaymentResults
    end
```

### Biểu đồ trạng thái Trip & Saga trong luồng Refund

```mermaid
stateDiagram-v2
    state "Trip: Paid | Saga: Completed" as Paid
    state "Trip: RefundPending | Saga: Compensating" as Pending
    state "Trip: Refunded | Saga: Compensated" as Refunded
    state "Trip: RefundNeedsAttention | Saga: NeedsAttention" as Attention

    [*] --> Paid
    Paid --> Pending : Admin duyệt POST /trips/{id}/refund-approval<br/>(Payment đã xác minh SUCCEEDED)
    Pending --> Refunded : Nhận PaymentRefunded<br/>hoặc Reconciler xác minh REFUNDED
    Pending --> Attention : Nhận PaymentRefundFailed<br/>(PAYMENT_NOT_FOUND / MISMATCH / REFUND_NOT_ALLOWED / INSUFFICIENT_FUNDS)
    Attention --> Pending : Admin duyệt lại với CÙNG reasonCode & evidenceReference<br/>(tái sử dụng key trip:{id}:refund:v1)
```

> **Lưu ý về `TripClosed`:** Chuyến đi đã phát `TripClosed(Paid)` cho `MatchingService` giải phóng tài xế ngay sau khi thu tiền thành công. Vì vậy khi Admin duyệt Refund về sau, `TripService` **không** phát lại `TripClosed`.

---

## 3. Bước 1 — Admin kích hoạt từ Frontend / HTTP qua ApiGateway

1. **Từ Frontend ([AdminPage.jsx](file:///e:/KienTrucPhanMem/SwiftRide/frontend/src/pages/Admin/AdminPage.jsx) & [tripApi.js](file:///e:/KienTrucPhanMem/SwiftRide/frontend/src/api/tripApi.js#L25-L29)):**
   - Tài khoản phải đăng nhập với `role = "Admin"` (tài khoản Admin chỉ được cấp khi khởi động thông qua `AdminBootstrapper` bằng `Identity__AdminBootstrap__Phone`/`Password` trong `.env`; `AuthAppService.RegisterAsync` chặn công khai chỉ cho đăng ký `Rider` hoặc `Driver`).
   - Admin nhập `tripId`, chọn 1 trong 2 mã lý do chuẩn trong `SagaRefundReasonCodes` ([PaymentSagaEvents.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/BuildingBlocks/SwiftRide.Contracts/Events/PaymentSagaEvents.cs#L68-L72)):
     - `APPROVED_CUSTOMER_REFUND`: Yêu cầu hoàn tiền của khách đã được duyệt.
     - `INVALID_TRIP_CHARGE`: Khoản thu chuyến đi không hợp lệ sau đối soát.
   - Nhập `evidenceReference` (mã hồ sơ/chứng từ hỗ trợ, tối đa `200` ký tự) và gọi:
     `POST /trips/{tripId}/refund-approval`
2. **Qua `ApiGateway` ([Program.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/ApiGateway/Program.cs#L30-L56) & `appsettings.json`):**
   - Route `"trips"` (`/trips/{**catch-all}`) proxy thẳng request sang `TripService (:5001)`.
   - Ngược lại, nếu client ngoài cố gọi `POST /payments/{id}/refund`, middleware tại `ApiGateway` cắt ngay trả **`403 Forbidden`** `{ code: "INTERNAL_ENDPOINT_ONLY" }`.
3. **Tại `TripService.Api` ([TripController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Api/Controllers/TripController.cs#L137-L146)):**
   - Attribute `[Authorize(Roles = "Admin")]` kết hợp `TripSecurity` ([TripSecurity.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Api/Security/TripSecurity.cs)) bắt buộc token hợp lệ ký `HmacSha256`, giữ nguyên claim `"role"` (`MapInboundClaims = false`) và `sub` phải là `Guid` hợp lệ (`UserId`).
   - Ủy quyền xử lý cho `TripRefundCoordinator.ApproveAsync(id, UserId, request.ReasonCode, request.EvidenceReference, cancellationToken)`.

---

## 4. Bước 2 — `TripRefundCoordinator`: Xác minh kép & phát lệnh `RefundPayment`

File: [TripRefundCoordinator.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/TripRefundCoordinator.cs)

Hàm `ApproveAsync(...)` chạy lần lượt qua **5 chốt kiểm tra**:

1. **Validate dữ liệu đầu vào (dòng 18–23):**
   - `tripId != Guid.Empty`, `approverId != Guid.Empty`.
   - `reasonCode` bắt buộc là `"INVALID_TRIP_CHARGE"` hoặc `"APPROVED_CUSTOMER_REFUND"`.
   - `evidenceReference` không rỗng, sau `Trim()` không quá `200` ký tự. Sai → `400 VALIDATION_ERROR`.
2. **Nạp Saga & xử lý Idempotent Replay (dòng 25–32):**
   - Tìm `PaymentSagaInstance` theo `TripId`; không thấy → `404 PAYMENT_SAGA_NOT_FOUND`.
   - Nếu `saga.State == PaymentSagaState.Compensating` và cùng `RefundReasonCode == reasonCode` + `RefundEvidenceReference == evidenceReference` → trả luôn `"RefundPending"` (không sinh command/outbox thừa).
   - Nếu `saga.State` không phải `Completed` hoặc `NeedsAttention`, hoặc `saga.PaymentId` null → `409 REFUND_NOT_READY`.
3. **Xác minh trực tiếp sang `PaymentService` bằng HTTP `GET` (dòng 35):**
   - Gọi `payments.GetByTripAsync(tripId, cancellationToken)` ([PaymentClient.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Clients/PaymentClient.cs#L32-L67), timeout `3s`).
   - `ServiceAuthorizationHandler` tự động ký Service JWT thời hạn `2 phút` chứa `sub = "trip-service"` và `scope = "payments:read"`.
   - Bên `PaymentsController.ByTrip` nhận diện đúng Service token (`PaymentSecurity.IsService(User, "payments:read")`) nên trả về `PaymentDetailResponse` nội bộ.
4. **Kiểm tra chéo giữa `Trip`, `TripFare`, `PaymentSaga` và `Payment` thật (dòng 36–54):**
   - `trip.Status` phải là `Paid` (khi `saga.State == Completed`) hoặc `RefundNeedsAttention` (khi `saga.State == NeedsAttention`, đồng thời `saga.RefundReasonCode` và `saga.RefundEvidenceReference` phải **khớp đúng bản ghi lần trước**).
   - `payment` trả về từ PaymentService phải thỏa mãn đồng thời:
     - `payment != null` và `payment.Id == saga.PaymentId`
     - `payment.TripId == tripId`
     - `payment.Status == PaymentState.SUCCEEDED`
     - `payment.Amount == trip.Fare!.Price`
     - `payment.Method == expectedMethod` (`WALLET` hoặc `CARD`)
   - Lệch bất kỳ điều kiện nào → ném `409 REFUND_NOT_READY` (`"Khoản thu chưa được xác minh để hoàn."`).
5. **Ghi nguyên tử vào SQL Server (dòng 56–68):**
   - Đọc `RefundSagaDeadlineSeconds` từ `TripWorkflowOptions` (mặc định `120s`, kiểm tra nằm trong `[10..3600]`).
   - Gọi `saga.ApproveRefund(paymentId, approverId, reasonCode, evidenceReference, commandId, deadline, now)` ([PaymentSagaInstance.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/PaymentSagaInstance.cs#L51-L74)):
     - Gọi `PaymentSagaTransitions.Next(..., ApprovedRefundForVerifiedCharge)` → `State = Compensating`.
     - Lưu audit: `RefundPaymentEventId = commandId`, `RefundReasonCode`, `RefundEvidenceReference`, `RefundApprovedBy`, `RefundApprovedAt`, `RefundDeadlineAt`.
     - Reset `RefundTimedOutAt = null`, `RefundFailureCode = null`.
   - Gọi `trip.MarkRefundPending()` → chuyển trạng thái từ `Paid` (hoặc `RefundNeedsAttention`) sang `RefundPending` và ghi thêm 1 dòng `TripStatusHistory`.
   - Ghi `OutboxMessages` record loại `RefundPayment` chứa:
     - `EventId = commandId`, `CorrelationId = tripId`, `CausationId = saga.ProcessPaymentEventId`
     - `TripId`, `PaymentId`, `Amount = payment.Amount`, `ReasonCode`
     - `IdempotencyKey = PaymentProtocol.TripRefundKey(tripId)` (`"trip:{tripId:D}:refund:v1"`).
   - `sagas.SaveChangesAsync(ct)` mở 1 transaction duy nhất trên `TripDbContext` lưu đồng thời Saga (`RowVersion` kiểm tra không bị sửa song song), `Trip`, `TripStatusHistory` và `OutboxMessages`.

### Phát sự kiện từ `TripOutboxPublisher`
File: [TripOutboxPublisher.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Outbox/TripOutboxPublisher.cs)
- Chạy nền mỗi **`5 giây`**, claim tối đa `50` dòng qua CTE `WITH (UPDLOCK, READPAST, ROWLOCK)` + `UPDATE ... OUTPUT inserted.Id` (lease `ClaimedUntil = SYSUTCDATETIME() + 120s` để nhiều instance không đẩy trùng).
- Publish `RefundPayment` vào RabbitMQ → routing tới queue `payment.refund-payment` (`QueueNames.PaymentRefundPayment`).

---

## 5. Bước 3 — `RefundPaymentConsumer`: Nhận lệnh, xử lý lỗi & tách Transaction

File: [RefundPaymentConsumer.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/RefundPaymentConsumer.cs)

1. **Validate metadata lệnh (dòng 23–30):**
   - Kiểm tra `EventId`, `TripId`, `PaymentId != Empty`, `CorrelationId == TripId`, `OccurredAt.Kind == Utc`, `SchemaVersion == V1`, `Amount > 0`, `IdempotencyKey == PaymentProtocol.TripRefundKey(TripId)`, `ReasonCode` thuộc `SagaRefundReasonCodes`.
   - Nếu sai format → ném `ArgumentException`. Trong `MessagingExtensions.cs`, `ArgumentException` nằm trong `retry.Ignore<ArgumentException>()` nên message đẩy thẳng sang `payment.refund-payment_error`, không retry vô ích.

2. **Chạy trong `unitOfWork.ExecuteAsync` (PostgreSQL Transaction, dòng 34–63):**
   - Bước A: Gọi `refundRepository.LockRequestAsync(command.IdempotencyKey, command.PaymentId, ct)` để giữ 2 `pg_advisory_xact_lock` tới hết transaction.
   - Bước B: Kiểm tra `AlreadyProcessedAsync(command.EventId, ct)` trên bảng `processed_messages`. Nếu đã có → return `0` (tránh xử lý lại message trùng).
   - Bước C: Truy vấn `db.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.Id == command.PaymentId, ct)`:
     - Không thấy `payment` → gọi `RecordOutcome(new PaymentRefundFailed(..., PAYMENT_NOT_FOUND))`.
     - Lệch `payment.TripId != command.TripId` hoặc `payment.Amount != command.Amount` → gọi `RecordOutcome(new PaymentRefundFailed(..., PAYMENT_MISMATCH))`.
   - Bước D: Gọi `refunds.RefundInsideTransactionAsync(command.PaymentId, new RefundPaymentRequest(command.ReasonCode), command.IdempotencyKey, ct)`.
   - Bước E: Thành công → gọi `RecordOutcome(new PaymentRefunded(..., command.ReasonCode))`: thêm `ProcessedMessage` (`MessageId = command.EventId`) + `OutboxMessage` (`Type = "PaymentRefunded"`, `Payload` kiểu `jsonb`, `CorrelationId = tripId`). Sau đó `UnitOfWork` gọi `SaveChangesAsync()` và `CommitAsync()`.

3. **Cơ chế Catch & Transaction thứ 2 khi nghiệp vụ từ chối xác định (dòng 65–89):**
   - Đây là điểm thiết kế cực kỳ quan trọng của `RefundPaymentConsumer`:
     - Khi `PaymentSettlement.Refund` hoặc `RefundAppService` ném `PaymentRuleException` (`REFUND_NOT_ALLOWED`, `REFUND_INSUFFICIENT_FUNDS`) hoặc `NotFoundException` (`PAYMENT_NOT_FOUND`), `UnitOfWork` ở Bước 2 **tự động Rollback** sạch sẽ toàn bộ biến động số dư / ledger / `FakeCardRefunds` và `ChangeTracker.Clear()`.
     - Khối `catch` bắt lỗi xác định đó và gọi `RecordFailureAsync(command, ex.Code, ct)`: mở **một `UnitOfWork` transaction hoàn toàn mới**, lấy lại lock, check lại `AlreadyProcessedAsync`, rồi **chỉ commit** `ProcessedMessages` + `OutboxMessages` chứa `PaymentRefundFailed` (với `FailureCode = ex.Code`).
   - Còn các lỗi hạ tầng (mất kết nối DB, timeout, `40P01` deadlock…) **không nằm trong khối `catch`** → văng ra ngoài để MassTransit Retry Exponential Backoff xử lý lại.

---

## 6. Bước 4 — `RefundAppService`, `RefundRepository` & `PaymentSettlement`: Khóa, Sổ cái & Thẻ

Ba lớp phối hợp theo tầng **Application → Infrastructure → Domain**:

### 6.1 Khóa giao dịch đồng thời ở `RefundRepository.cs`
File: [RefundRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Repositories/RefundRepository.cs)

```csharp
public async Task LockRequestAsync(string key, Guid paymentId, CancellationToken cancellationToken)
{
    if (db.Database.CurrentTransaction is null)
        throw new InvalidOperationException("Refund locks require a transaction.");
    foreach (var resource in new[] { "refund-key:" + key, "refund-payment:" + paymentId.ToString("D") })
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({resource}, 0))", cancellationToken);
}
```

- **Tại sao phải khóa cả 2 resource (`refund-key:` và `refund-payment:`)?**
  - `"refund-key:" + key`: chặn 2 request dùng **cùng `IdempotencyKey`** chạy song song vượt qua bước `GetByIdempotencyKeyAsync` cùng lúc.
  - `"refund-payment:" + paymentId`: chặn 2 request dùng **2 key khác nhau nhưng trỏ vào cùng 1 `PaymentId`** chạy song song.
  - Lock gắn theo transaction PostgreSQL (`pg_advisory_xact_lock`), tự giải phóng khi `Commit` hoặc `Rollback`.

### 6.2 Xử lý ứng dụng ở `RefundAppService.cs`
File: [RefundAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/RefundAppService.cs)

`RefundInsideTransactionAsync(...)` chạy bên trong transaction sẵn có của Caller (`RefundPaymentConsumer` hoặc `RefundAsync` HTTP):
1. **Validate (`Validate`):** `paymentId != Empty`, `Reason` 1–500 ký tự, `idempotencyKey` 1–100 ký tự.
2. **Khóa kép (`refunds.LockRequestAsync`):** gọi hàm khóa ở mục 6.1.
3. **Check Idempotency theo `RefundReceipt` (`refund_receipts`):**
   - Đọc `refunds.GetByIdempotencyKeyAsync(idempotencyKey, ct)`.
   - Nếu đã tồn tại `receipt`:
     - Kiểm tra `receipt.PaymentId != paymentId || receipt.Reason != reason` → nếu khác payload thì ném **`409 IDEMPOTENCY_CONFLICT`**.
     - Nếu khớp hoàn toàn → trả ngay `receipt.Response` (`REFUNDED`) **mà không khóa ví hay trừ ledger lần 2**.
   - Bảng `refund_receipts` trong `Configurations.cs` còn đặt **Unique Index trên `PaymentId`**, chặn triệt để 1 `Payment` có 2 biên lai refund ở tầng DB.
4. **Nạp `Payment` & Khóa 3 ví chống Deadlock (`accounts.GetForUpdateAsync`):**
   - `payments.GetByIdAsync(paymentId, ct)` load sẵn danh sách `Entries` (`LedgerEntry`). Không có → `404 PAYMENT_NOT_FOUND`.
   - Lấy danh sách `AccountId` khác nhau từ `payment.Entries`.
   - [AccountRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Repositories/AccountRepository.cs#L16-L33) sắp xếp `accountIds.Distinct().OrderBy(id => id)` rồi chạy khóa bi quan PostgreSQL:
     ```sql
     SELECT id, owner_id, owner_type, balance, xmin
     FROM accounts
     WHERE id = ANY(@orderedIds)
     ORDER BY id FOR UPDATE
     ```
     Khóa theo thứ tự `Id` tăng dần giúp loại bỏ hoàn toàn deadlock vòng chờ giữa các giao dịch thanh toán & hoàn tiền song song.
5. **Gọi Domain Service `PaymentSettlement.Refund(payment, locked)`** (chi tiết ở mục 6.3).
6. **Nếu phương thức gốc là `CARD` (`FakeCardAuthorizationGateway.RefundAsync`):**
   - Kiểm tra `cardGateway is not null` (nếu thiếu cấu hình FakeCard → `ValidationException("CARD refund is not configured.")`).
   - Tại [FakeCardAuthorizationGateway.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/FakeCardAuthorizationGateway.cs#L56-L89) (chạy chung transaction):
     - Lấy lock `"fake-card-refund:" + authorizationKey`.
     - Check `fake_card_refunds` theo `refundKey` (khớp payload → return; khác payload → `IDEMPOTENCY_CONFLICT`) và kiểm tra chưa có refund key khác cho cùng `authorizationKey` (bảng có Unique Index `AuthorizationKey`).
     - Kiểm tra `fake_card_authorizations` theo `authorizationKey = payment.IdempotencyKey` phải có `Result == Approved` và khớp `Amount`.
     - Thêm bản ghi `FakeCardRefund`.
7. **Lưu `RefundReceipt`:** `refunds.AddAsync(new RefundReceipt(idempotencyKey, paymentId, reason, new(PaymentState.REFUNDED), DateTime.UtcNow), ct)`.

### 6.3 Đảo sổ cái kép ở `PaymentSettlement.Refund`
File: [PaymentSettlement.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Domain/Services/PaymentSettlement.cs#L30-L56)

1. Kiểm tra `payment.Status == PaymentStatus.Succeeded` và chưa có `LedgerEntry` nào loại `EntryType.Refund`; sai → `REFUND_NOT_ALLOWED`.
2. Kiểm tra bộ 3 `Charge` entries gốc phải đầy đủ và cân bằng (`charges.Length == 3`, 3 `AccountId` khác nhau, `Sum(Amount) == 0`, tổng tiền âm bằng `-payment.Amount`), và khớp đúng 3 tài khoản trong `locked` (`Source` là `Rider` nếu `WALLET` hoặc `Gateway` nếu `CARD`, cùng `Driver` và `Platform`).
3. **Tính phần đảo trực tiếp từ `Charge` gốc:**
   ```csharp
   var changes = charges.Select(e => (accounts.Single(a => a.Id == e.AccountId), -e.Amount)).ToArray();
   ```
   > **Tại sao không chia lại theo `DriverRate` hiện tại?** Nếu lúc thu tiền `DriverRate = 0.8` (chuyến `100.000đ` chia `Driver +80.000`, `Platform +20.000`), mà về sau admin đổi `DriverRate = 0.75`, việc đảo theo rate mới sẽ gây sai lệch sổ cái (`-75k/-25k`). Đảo trực tiếp `-e.Amount` đảm bảo bù trừ chính xác `Driver -80.000`, `Platform -20.000`, `Source +100.000` (tổng = `0`).
4. **Kiểm tra số dư khi hoàn tiền (`ValidateBalances(..., refund: true)`):**
   - Cộng `next = account.Balance + delta`. Nếu `account.OwnerType != OwnerType.Gateway` (tức `Driver` hoặc `Platform`) mà `next < 0` → ném `PaymentRuleException("REFUND_INSUFFICIENT_FUNDS", "Account has insufficient funds.")`.
5. **Cập nhật Domain:** Gọi `payment.MarkRefunded()` (`Status = Refunded`), cập nhật `account.Balance += delta`, và thêm 3 `LedgerEntry` có `EntryType = EntryType.Refund`.

---

## 7. Bước 5 — `TripRefundResultHandler`: Nhận kết quả `PaymentRefunded` / `PaymentRefundFailed`

1. **`PaymentOutboxPublisher.cs` ([PaymentOutboxPublisher.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/PaymentOutboxPublisher.cs)):**
   - Poll mỗi `5s` bảng `outbox_messages` bằng `SELECT * FROM outbox_messages WHERE processed_at IS NULL ORDER BY occurred_at, id LIMIT 50 FOR UPDATE SKIP LOCKED`.
   - Publish `PaymentRefunded` lên `trip.payment-refunded` hoặc `PaymentRefundFailed` lên `trip.payment-refund-failed`.
2. **`TripRefundResultHandler.cs` ([TripRefundResultHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/TripRefundResultHandler.cs)):**
   - Nhận tin từ `PaymentRefundedConsumer` / `PaymentRefundFailedConsumer` ([RefundResultConsumers.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Messaging/RefundResultConsumers.cs)).
   - **Check metadata:** `EventId`, `TripId`, `PaymentId`, `CorrelationId == TripId`, `CausationId == commandId` (khác rỗng), `SchemaVersion == V1`, `OccurredAt != default`.
   - **Check trùng bằng `EventId` + SHA-256 `PayloadHash`:** đọc `ProcessedPaymentResults`:
     - Trùng `EventId`, `TripId`, `EventType`, `PayloadHash` → return ngay (no-op).
     - Trùng `EventId` nhưng khác nội dung → throw `InvalidOperationException`.
   - **Nhánh Replay muộn khi Saga đã `Compensated` (dòng 59–68):** Nếu nhận được `PaymentRefunded` khác `EventId` (ví dụ do `Reconciler` và `Consumer` chốt sát nhau) nhưng khớp `RefundPaymentEventId`, `PaymentId`, `RefundReasonCode`, `TripStatus.Refunded`, `Fare.Price` → chỉ ghi checkpoint `ProcessedPaymentResults` rồi save & return.
   - **Xác thực Saga & Trip đang hoạt động (dòng 69–72):** Bắt buộc `saga.State == Compensating`, `saga.RefundPaymentEventId == commandId`, `saga.PaymentId == paymentId`, `saga.CorrelationId == tripId`, `trip.Status == RefundPending`.
   - **Nếu là `PaymentRefunded` (dòng 74–81):**
     - Đối chiếu `trip.Fare?.Price == refunded.Amount` và `saga.RefundReasonCode == refunded.ReasonCode`.
     - Gọi `saga.Apply(PaymentSagaSignal.PaymentRefunded, UtcNow)` → **`Compensated`**.
     - Gọi `trip.MarkRefunded()` → **`Refunded`** (+ dòng `TripStatusHistory`).
   - **Nếu là `PaymentRefundFailed` (dòng 82–91):**
     - Chỉ chấp nhận mã lỗi thuộc `SagaRefundFailureCodes`: `PAYMENT_NOT_FOUND`, `PAYMENT_MISMATCH`, `REFUND_NOT_ALLOWED`, `REFUND_INSUFFICIENT_FUNDS`.
     - Gọi `saga.Apply(PaymentSagaSignal.RefundRejected, UtcNow)` → **`NeedsAttention`**, ghi `saga.RefundFailureCode = failed.FailureCode`.
     - Gọi `trip.MarkRefundNeedsAttention()` → **`RefundNeedsAttention`** (+ dòng `TripStatusHistory`).
   - **Commit cùng transaction (`sagas.SaveChangesAsync`):** Lưu đồng thời `PaymentSagas`, `Trips`, `TripStatusHistory`, và `ProcessedPaymentResults`.

---

## 8. Bước 6 — Timeout & Đối soát chủ động (`PaymentSagaTimeoutScheduler` + `PaymentSagaReconciler`)

Khi `RefundPayment` bị kẹt (RabbitMQ tắt lâu, consumer lỗi chưa về kịp quá `RefundDeadlineAt` = 120s):

1. **Đánh dấu quá hạn ở `PaymentSagaTimeoutDispatcher` ([PaymentSagaTimeoutScheduler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Sagas/PaymentSagaTimeoutScheduler.cs#L66-L75)):**
   - Mỗi `5s`, query bằng SQL Server lock:
     ```sql
     SELECT TOP (@batchSize) * FROM dbo.PaymentSagas WITH (UPDLOCK, READPAST, ROWLOCK)
     WHERE State = 'Compensating'
       AND RefundTimedOutAt IS NULL
       AND RefundDeadlineAt <= SYSUTCDATETIME()
     ORDER BY RefundDeadlineAt, Id
     ```
   - Chỉ gán `saga.RefundTimedOutAt = now`. **Không** tự chuyển sang thất bại và **không** tự phát `RefundPayment` mới.

2. **Đối soát HTTP mỗi 15 giây ở `PaymentSagaReconciler` ([PaymentSagaReconciler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Sagas/PaymentSagaReconciler.cs#L91-L113)):**
   - Lấy tối đa `50` chuyến mỗi lượt (phân trang `refundOffset` round-robin) có `State == Compensating && RefundTimedOutAt != null`.
   - Gọi 2 HTTP `GET` sang `PaymentService` (qua `IPaymentClient` kèm Service JWT `payments:read`):
     1. `client.GetByTripAsync(tripId)` (`GET /payments/by-trip/{tripId}`): kiểm tra `payment != null && payment.Id == saga.PaymentId && payment.Status == PaymentState.REFUNDED`.
     2. `client.GetRefundByKeyAsync(PaymentProtocol.TripRefundKey(tripId))` (`GET /payments/refunds/by-key/{key}`): kiểm tra `receipt?.PaymentId == saga.PaymentId && receipt.Status == PaymentState.REFUNDED && receipt.ReasonCode == saga.RefundReasonCode`.
   - Nếu cả 2 đều khớp → gọi `TripRefundResultHandler.ReconcileAsync(saga, payment.Amount, ct)` (dựng `PaymentRefunded` với `CausationId = saga.RefundPaymentEventId` và chạy qua đúng pipeline `HandleAsync` ở Bước 5 để chuyển Saga → `Compensated`, Trip → `Refunded`).
   - Nếu Payment chưa `REFUNDED` hoặc mạng lỗi → giữ nguyên `Compensating` để thử lại sau `15s`.

---

## 9. Đường nội bộ trực tiếp `POST /payments/{id}/refund` & Ma trận lỗi HTTP

### Endpoint `PaymentsController.Refund`
File: [PaymentsController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Api/Controllers/PaymentsController.cs#L37-L44)

- Route: `POST /payments/{id:guid}/refund`
- Security: `[Authorize(Policy = PaymentProtocol.RefundPolicy)]` (`sub == "trip-service"` và `scope` chứa `payments:refund`), đồng thời bị `ApiGateway` chặn bằng `403 INTERNAL_ENDPOINT_ONLY` nếu request đi từ ngoài vào qua Gateway.
- Header bắt buộc: `Idempotency-Key` (1–100 ký tự). Body: `{ "reason": "..." }` (1–500 ký tự).
- Gọi `PaymentAppService.RefundAsync` → `RefundAppService.RefundAsync` → `UnitOfWork.ExecuteAsync` → `RefundInsideTransactionAsync`.
- Thành công trả **`200 OK`** `{ "status": "REFUNDED" }`.

### Ma trận lỗi HTTP (từ `ExceptionMiddleware` của 2 service)

| Service | Exception | HTTP Status | `code` trả về | Ý nghĩa |
|---|---|---:|---|---|
| **ApiGateway** | Route middleware | `403` | `INTERNAL_ENDPOINT_ONLY` | Gọi trực tiếp `POST /payments/{id}/refund` từ ngoài vào qua Gateway |
| **TripService** | `ValidationException` | `400` | `VALIDATION_ERROR` | `reasonCode` sai chuẩn hoặc `evidenceReference` rỗng / > 200 ký tự |
| **TripService** | `NotFoundException` | `404` | `PAYMENT_SAGA_NOT_FOUND` / `TRIP_NOT_FOUND` | Chưa có Saga hoặc không tìm thấy chuyến |
| **TripService** | `ConflictException` | `409` | `REFUND_NOT_READY` | Trip/Saga chưa ở `Paid`/`Completed` (hoặc `NeedsAttention`), hoặc đối soát HTTP sang Payment thấy chưa `SUCCEEDED` / lệch số tiền/phương thức |
| **TripService** | `DbUpdateConcurrencyException` | `409` | `CONCURRENCY_CONFLICT` | RowVersion của `Trip` hoặc `PaymentSagaInstance` bị cập nhật đồng thời |
| **TripService** | `DownstreamException` | `502` / `504` | `PAYMENT_UNAVAILABLE` / `PAYMENT_TIMEOUT` | Lỗi gọi HTTP `GET /payments/by-trip/{tripId}` khi xác minh trước duyệt |
| **PaymentService** | `ValidationException` | `400` | `VALIDATION_ERROR` | Thiếu `Idempotency-Key` / `Reason`, token thẻ không hợp lệ hoặc FakeCard chưa bật |
| **PaymentService** | `NotFoundException` | `404` | `PAYMENT_NOT_FOUND` / `ACCOUNT_NOT_FOUND` | Không tìm thấy giao dịch hoặc ví tương ứng |
| **PaymentService** | `PaymentRuleException` | `409` | `REFUND_NOT_ALLOWED` | Payment không ở `SUCCEEDED` / đã refund rồi / ledger `CHARGE` không hợp lệ |
| **PaymentService** | `PaymentRuleException` | `409` | `REFUND_INSUFFICIENT_FUNDS` | Tài khoản `Driver` hoặc `Platform` không đủ số dư để trừ hoàn tiền |
| **PaymentService** | `ConflictException` | `409` | `IDEMPOTENCY_CONFLICT` | Dùng lại `Idempotency-Key` với `PaymentId`/`Reason` khác, hoặc thẻ đã refund bằng key khác |
| **PaymentService** | `PostgresException` (`23505`/`40001`/`40P01`) | `409` | `CONCURRENCY_CONFLICT` | Vi phạm Unique Index hoặc xung đột serializable/deadlock |

---

## 10. Bảng tổng hợp DB, Khóa đồng thời, Hàng đợi & File mã nguồn

### 10.1 Dữ liệu lưu trữ ở 2 DB

| DB | Bảng | Dữ liệu & Ràng buộc quan trọng cho Refund |
|---|---|---|
| **SQL Server (`TripDb :1434`)** | `dbo.PaymentSagas` | `TripId` (Unique), `CorrelationId` (Unique), `State`, `PaymentId`, `RefundPaymentEventId`, `RefundReasonCode`, `RefundEvidenceReference` (`max 200`), `RefundApprovedBy`, `RefundApprovedAt`, `RefundDeadlineAt`, `RefundTimedOutAt`, `RefundFailureCode`, `RowVersion` |
| **SQL Server (`TripDb :1434`)** | `dbo.Trips` & `dbo.TripStatusHistory` | `Status` (`Paid` → `RefundPending` → `Refunded` / `RefundNeedsAttention`) + lịch sử từng bước |
| **SQL Server (`TripDb :1434`)** | `dbo.OutboxMessages` | Chứa `RefundPayment` chờ `TripOutboxPublisher` (`UPDLOCK, READPAST, ROWLOCK`) |
| **SQL Server (`TripDb :1434`)** | `dbo.ProcessedPaymentResults` | `EventId` + `PayloadHash` (SHA-256) chống xử lý trùng `PaymentRefunded` / `PaymentRefundFailed` |
| **PostgreSQL (`PayDb :5433`)** | `payments` | `Status` (`SUCCEEDED` → `REFUNDED`), `TripId` (Unique), `IdempotencyKey` (Unique) |
| **PostgreSQL (`PayDb :5433`)** | `accounts` | `balance` (`numeric(18,2)`), `xmin` RowVersion; khóa `ORDER BY id FOR UPDATE` |
| **PostgreSQL (`PayDb :5433`)** | `ledger_entries` | 3 dòng `CHARGE` gốc + 3 dòng `REFUND` đảo dấu (tổng `= 0`) |
| **PostgreSQL (`PayDb :5433`)** | `refund_receipts` | `idempotency_key` (PK), `payment_id` (Unique), `reason`, `status` (`REFUNDED`) |
| **PostgreSQL (`PayDb :5433`)** | `fake_card_refunds` | `idempotency_key` (PK), `authorization_key` (Unique FK tới `fake_card_authorizations`), `amount` |
| **PostgreSQL (`PayDb :5433`)** | `processed_messages` & `outbox_messages` | Checkpoint `MessageId` + payload `jsonb` (`PaymentRefunded` / `PaymentRefundFailed`) cho `PaymentOutboxPublisher` (`FOR UPDATE SKIP LOCKED`) |

### 10.2 Hàng đợi & Contracts

- **Command / Events (`src/BuildingBlocks/SwiftRide.Contracts/Events/PaymentSagaEvents.cs`):** `RefundPayment`, `PaymentRefunded`, `PaymentRefundFailed`, `SagaRefundReasonCodes`, `SagaRefundFailureCodes`.
- **HTTP Contracts & Protocol (`src/BuildingBlocks/SwiftRide.Contracts/Payments/PaymentContracts.cs`):** `RefundPaymentRequest`, `RefundPaymentResponse`, `RefundReceiptStatusResponse`, `PaymentProtocol.TripRefundKey(tripId)`.
- **Queues (`src/BuildingBlocks/SwiftRide.Contracts/Events/QueueNames.cs`):**
  - `payment.refund-payment` (`RefundPayment`)
  - `trip.payment-refunded` (`PaymentRefunded`)
  - `trip.payment-refund-failed` (`PaymentRefundFailed`)

### 10.3 Danh sách file mã nguồn tham chiếu

- **Frontend Admin:** [AdminPage.jsx](file:///e:/KienTrucPhanMem/SwiftRide/frontend/src/pages/Admin/AdminPage.jsx), [tripApi.js](file:///e:/KienTrucPhanMem/SwiftRide/frontend/src/api/tripApi.js)
- **ApiGateway:** [Program.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/ApiGateway/Program.cs), [appsettings.json](file:///e:/KienTrucPhanMem/SwiftRide/src/ApiGateway/appsettings.json)
- **TripService:**
  - [TripController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Api/Controllers/TripController.cs)
  - [TripSecurity.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Api/Security/TripSecurity.cs)
  - [TripRefundCoordinator.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/TripRefundCoordinator.cs)
  - [PaymentSagaInstance.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/PaymentSagaInstance.cs)
  - [PaymentSagaTransitions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/PaymentSagaTransitions.cs)
  - [TripRefundResultHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/TripRefundResultHandler.cs)
  - [PaidState.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Domain/States/PaidState.cs) & [RefundPendingState.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Domain/States/RefundPendingState.cs)
  - [TripOutboxPublisher.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Outbox/TripOutboxPublisher.cs)
  - [RefundResultConsumers.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Messaging/RefundResultConsumers.cs)
  - [PaymentSagaTimeoutScheduler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Sagas/PaymentSagaTimeoutScheduler.cs)
  - [PaymentSagaReconciler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Sagas/PaymentSagaReconciler.cs)
  - [PaymentClient.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Clients/PaymentClient.cs) & [ServiceAuthorizationHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Clients/ServiceAuthorizationHandler.cs)
  - [PaymentSagaConfiguration.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Persistence/Configurations/PaymentSagaConfiguration.cs)
- **PaymentService:**
  - [PaymentsController.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Api/Controllers/PaymentsController.cs)
  - [PaymentSecurity.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Api/Security/PaymentSecurity.cs)
  - [PaymentAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/PaymentAppService.cs)
  - [RefundAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/RefundAppService.cs)
  - [PaymentSettlement.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Domain/Services/PaymentSettlement.cs) & [Payment.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Domain/Entities/Payment.cs)
  - [RefundPaymentConsumer.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/RefundPaymentConsumer.cs)
  - [RefundRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Repositories/RefundRepository.cs) & [AccountRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Repositories/AccountRepository.cs)
  - [FakeCardAuthorizationGateway.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/FakeCardAuthorizationGateway.cs)
  - [PaymentOutboxPublisher.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/PaymentOutboxPublisher.cs)
  - [Configurations.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Persistence/Configurations.cs) & [ExceptionMiddleware.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Api/Middleware/ExceptionMiddleware.cs)
