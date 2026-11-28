# Payment Factory (+ Strategy) & Payment Saga trong SwiftRide

> **Tài liệu đối chiếu trực tiếp mã nguồn hiện tại** của `PaymentService`, `TripService` và `BuildingBlocks`.
> Tóm tắt nhanh mối quan hệ giữa 2 phần:
> - **Payment Saga** (nằm ở `TripService` làm điều phối viên, giao tiếp bất đồng bộ với `PaymentService`) trả lời câu hỏi: **"Khi nào thu tiền, chờ kết quả ra sao, quá hạn xử lý thế nào và khi nào được phép hoàn tiền?"**
> - **Payment Factory + Strategy** (nằm bên trong `PaymentService`) trả lời câu hỏi: **"Khi nhận được lệnh thu tiền cho một chuyến, xử lý `WALLET` hay `CARD` bằng thuật toán và tài khoản nguồn nào?"**

---

## Mục lục

1. [Phần 1 — Payment Factory & Strategy Pattern (`PaymentService`)](#phần-1--payment-factory--strategy-pattern-paymentservice)
2. [Phần 2 — Payment Saga & Compensation Saga (`TripService` ↔ `PaymentService`)](#phần-2--payment-saga--compensation-saga-tripservice--paymentservice)
3. [Phần 3 — Bản đồ đọc code theo thứ tự & Câu hỏi vấn đáp thường gặp](#phần-3--bản-đồ-đọc-code-theo-thứ-tự--câu-hỏi-vấn-đáp-thường-gặp)

---

## Phần 1 — Payment Factory & Strategy Pattern (`PaymentService`)

### 1.1 Ý tưởng và cấu trúc lớp

Trong `PaymentService`, hai phương thức thanh toán **Ví nội bộ (`WALLET`)** và **Thẻ (`CARD`)** có quy trình hoàn toàn khác nhau:
- `WALLET`: không được phép có `CardToken`; kiểm tra số dư ví `Rider` và trừ tiền trực tiếp từ ví `Rider`.
- `CARD`: kiểm tra cờ `FakeCard.Enabled`, bắt buộc có `CardToken`, gọi cổng giả lập `ICardAuthorizationGateway`; có thể rơi vào trạng thái `Unknown` (`PENDING`) chứ không nhất thiết ra kết quả cuối ngay lập tức; nếu `Approved` thì lấy tiền từ tài khoản thanh toán bù trừ `Gateway`.

Thay vì viết `if/else` hoặc `switch` dài trong `PaymentCheckoutService`, hệ thống áp dụng **Strategy + Factory Pattern**:

| Thành phần | Vai trò | File nguồn |
|---|---|---|
| `IPaymentMethodProcessor` (Strategy Interface) | Khai báo `PaymentMethod Method` và `Task SettleAsync(Payment, CreatePaymentRequest, CancellationToken)` | `src/PaymentService/PaymentService.Application/Interfaces/IPaymentMethodProcessor.cs` |
| `WalletPaymentProcessor` (Concrete Strategy) | Xử lý thanh toán `WALLET` | `src/PaymentService/PaymentService.Application/Services/WalletPaymentProcessor.cs` |
| `CardPaymentProcessor` (Concrete Strategy) | Xử lý thanh toán `CARD` qua `ICardAuthorizationGateway` | `src/PaymentService/PaymentService.Application/Services/CardPaymentProcessor.cs` |
| `IPaymentMethodProcessorFactory` / `PaymentMethodProcessorFactory` (Factory) | Gom danh sách strategy từ DI vào Dictionary và trả về đúng processor theo `PaymentMethod` | `src/PaymentService/PaymentService.Application/Services/PaymentMethodProcessorFactory.cs` |
| `PaymentCheckoutService` (Context / Caller) | Validate request, khóa chống trùng, tạo thực thể `Payment`, gọi Factory chạy Strategy và lưu DB | `src/PaymentService/PaymentService.Application/Services/PaymentCheckoutService.cs` |
| `PaymentSettlement` & `MoneyRules` (Pure Domain) | Chia tiền `DriverRate` không lệch xu và ghi sổ cái kép (Double-Entry Ledger) | `src/PaymentService/PaymentService.Domain/Services/PaymentSettlement.cs`<br>`src/PaymentService/PaymentService.Domain/Rules/MoneyRules.cs` |

```mermaid
flowchart TD
    A[PaymentCheckoutService.CreateInsideTransactionAsync] --> B[Lock IdempotencyKey & TripId<br/>pg_advisory_xact_lock]
    B --> C{Đã có Payment<br/>cùng key / TripId?}
    C -->|Cùng key & payload| R[Trả Payment cũ<br/>Idempotent Replay]
    C -->|Cùng key khác payload / trùng Trip| ERR[Throw ConflictException 409]
    C -->|Chưa có| D[factory.For request.Method]
    D -->|WALLET| W[WalletPaymentProcessor.SettleAsync]
    D -->|CARD| CA[CardPaymentProcessor.SettleAsync]
    D -->|Không cấu hình| VERR[ValidationException]
    W --> W1[Khóa 3 ví theo thứ tự Id:<br/>Rider, Driver, Platform]
    W1 --> W2[PaymentSettlement.ChargeWallet]
    CA --> CA1[gateway.AuthorizeAsync token, key, amount]
    CA1 -->|Unknown| PND[payment.BeginAttempt → PENDING<br/>Chưa ghi ledger]
    CA1 -->|Approved / Declined| CA2[Khóa 3 ví theo thứ tự Id:<br/>Gateway, Driver, Platform]
    CA2 --> CA3[PaymentSettlement.ChargeCard]
```

---

### 1.2 Cách đăng ký DI và rào chắn môi trường (`DependencyInjection.cs`)

Tại `src/PaymentService/PaymentService.Infrastructure/DependencyInjection.cs`:
- **Luôn đăng ký:** `WalletPaymentProcessor` (`IPaymentMethodProcessor`) và `PaymentMethodProcessorFactory` (`IPaymentMethodProcessorFactory`).
- **Chỉ đăng ký khi `Development` hoặc `Testing`:** `FakeCardAuthorizationGateway` và `CardPaymentProcessor`.
- Kết hợp với kiểm tra startup trong `src/PaymentService/PaymentService.Api/Program.cs`:
  - Bắt buộc `!options.FakeCard.Enabled || Development || Testing`. Nếu bật thẻ giả lập ngoài môi trường Dev/Test, service từ chối khởi động ngay (Fail-Fast).
  - Nếu chạy ở Production (không đăng ký `CardPaymentProcessor`), lời gọi `factory.For(PaymentMethod.CARD)` sẽ ném `ValidationException("Payment method CARD is not configured.")`.

Trong `PaymentMethodProcessorFactory.cs`:

```csharp
public sealed class PaymentMethodProcessorFactory(IEnumerable<IPaymentMethodProcessor> processors)
    : IPaymentMethodProcessorFactory
{
    private readonly IReadOnlyDictionary<PaymentMethod, IPaymentMethodProcessor> _processors =
        processors.ToDictionary(processor => processor.Method);

    public IPaymentMethodProcessor For(PaymentMethod method) =>
        _processors.TryGetValue(method, out var processor)
            ? processor
            : throw new ValidationException($"Payment method {method} is not configured.");
}
```

> **Lưu ý trong `PaymentCheckoutService.cs`:** dòng fallback `processors ?? new PaymentMethodProcessorFactory([new WalletPaymentProcessor(accounts, options)])` chỉ để hỗ trợ unit test khởi tạo trực tiếp `PaymentCheckoutService` mà không truyền Factory; khi chạy app thật, DI luôn cấp đủ các processor đã đăng ký.

---

### 1.3 So sánh chi tiết `WalletPaymentProcessor` vs `CardPaymentProcessor`

1. **`WalletPaymentProcessor.cs` (`PaymentMethod.WALLET`):**
   - Chặn nếu `request.CardToken is not null` (`ValidationException`).
   - Gọi `PaymentProcessorAccounts.LockAsync(accounts, request, OwnerType.Rider, ct)` để tìm và khóa 3 tài khoản theo thứ tự `Id` tăng dần: **Ví Rider**, **Ví Driver**, **Ví Platform**.
   - Gọi `PaymentSettlement.ChargeWallet`:
     - Nếu `Rider.Balance < Amount` → `payment.CompleteWalletAttempt(rider.Balance)` đánh dấu `PaymentStatus.Failed` (`INSUFFICIENT_FUNDS`), **không ghi dòng ledger nào**.
     - Nếu đủ tiền → trừ ví `Rider`, cộng ví `Driver` & `Platform`, đánh dấu `PaymentStatus.Succeeded`, tạo 3 `LedgerEntry` (`Charge`).

2. **`CardPaymentProcessor.cs` (`PaymentMethod.CARD`):**
   - Kiểm tra `options.FakeCard.Enabled` và `request.CardToken` không rỗng.
   - Gọi `ICardAuthorizationGateway.AuthorizeAsync(request.CardToken, request.IdempotencyKey, request.Amount, ct)`.
   - Cổng giả lập `FakeCardAuthorizationGateway.cs` (bảng `fake_card_authorizations`, khóa `pg_advisory_xact_lock` theo `"fake-card-auth:" + idempotencyKey`) nhận 3 token cố định trong `CardAuthorizationResult.cs`:

| `CardToken` | Kết quả từ Gateway | Hành động của `CardPaymentProcessor` + `PaymentSettlement` | Trạng thái `Payment` |
|---|---|---|---|
| `test-card-approved` | `Approved` | Khóa `Gateway`, `Driver`, `Platform` → `ChargeCard(..., approved: true)` ghi 3 `LedgerEntry` (`Charge`) | `Succeeded` |
| `test-card-declined` | `Declined` | Khóa 3 tài khoản → `ChargeCard(..., approved: false)` gán lý do `"CARD_DECLINED"`, không ghi ledger | `Failed` |
| `test-card-unknown` | `Unknown` | Gọi `payment.BeginAttempt()` rồi `return` ngay (chưa khóa/ghi ledger, chưa chốt kết quả) | `Pending` |

---

### 1.4 Chia tiền `MoneyRules` & Sổ cái kép `PaymentSettlement`

Ví dụ chuyến đi giá **100.000đ**, cấu hình `Payment:DriverRate = 0.8`:
- **`MoneyRules.Split(100000, 0.8)`:**
  - `DriverAmount = decimal.Round(100000 * 0.8m, 2, MidpointRounding.AwayFromZero)` = **80.000đ**.
  - `PlatformAmount = 100000 - 80000` = **20.000đ** (lấy phần dư để tổng luôn khít 100%, không bao giờ lệch 1 xu do làm tròn 2 lần).
- **Double-Entry Bookkeeping trong `PaymentSettlement.Apply`:**
  Mỗi giao dịch thành công bắt buộc tạo đúng **3 bút toán `LedgerEntry`** có tổng đại số **bằng 0**:

| Tài khoản (`OwnerType`) | Thanh toán `WALLET` | Thanh toán `CARD` (`Approved`) | Refund (đảo đúng `CHARGE` gốc) |
|---|---:|---:|---:|
| `Rider` (hoặc `Gateway` nếu `CARD`) | `-100.000` | `Gateway: -100.000` | `+100.000` |
| `Driver` | `+80.000` | `+80.000` | `-80.000` |
| `Platform` | `+20.000` | `+20.000` | `-20.000` |
| **Tổng cộng (`Sum`)** | **`0`** | **`0`** | **`0`** |

- Hàm `PaymentSettlement.ValidateBalances`: cấm tuyệt đối `Rider`, `Driver`, `Platform` có số dư `< 0`. Chỉ duy nhất `OwnerType.Gateway` (tài khoản đối ứng thanh toán thẻ) được phép mang số dư âm.

---

### 1.5 Cơ chế Transaction, Idempotency & Chống Deadlock trong `PaymentService`

1. **`UnitOfWork.cs` (`ExecuteAsync`):**
   - Mở transaction PostgreSQL; từ chối nested transaction (`CurrentTransaction is not null`).
   - Chạy callback nghiệp vụ → `SaveChangesAsync()` → `CommitAsync()`. Nếu có lỗi sẽ `RollbackAsync()` và `db.ChangeTracker.Clear()`.
   - Cả Strategy lẫn Domain **không tự mở transaction**, giúp `PaymentCheckoutService` chạy được cả trong API lẫn trong Transaction chung của Consumer RabbitMQ (`ProcessPaymentConsumer` + Outbox).
2. **Chống Double-Charge (`PaymentRepository.LockRequestAsync`):**
   - Thực thi `SELECT pg_advisory_xact_lock(hashtextextended({resource}, 0))` cho cả 2 khóa: `"payment-key:" + key` và `"payment-trip:" + tripId`.
   - Đảm bảo dù 2 request dùng **cùng key** hoặc **2 key khác nhau cho cùng 1 chuyến**, PostgreSQL đều xếp hàng tuần tự tới khi transaction commit/rollback; kết hợp Unique Index trên `Payments(TripId)` và `Payments(IdempotencyKey)`.
3. **Chống Deadlock khóa nhiều ví (`AccountRepository.GetForUpdateAsync`):**
   - Sắp xếp `accountIds.Distinct().OrderBy(id => id)` rồi mới query PostgreSQL:
     `SELECT id, owner_id, owner_type, balance, xmin FROM accounts WHERE id = ANY({orderedIds}) ORDER BY id FOR UPDATE`.
   - Mọi transaction luôn khóa các ví theo cùng một thứ tự `Id` tăng dần → loại bỏ hoàn toàn deadlock vòng chờ (`40P01`).

---

### 1.6 Tại sao `Refund` không đi qua Factory?

Tại `src/PaymentService/PaymentService.Application/Services/RefundAppService.cs`:
- Lúc hoàn tiền, bản ghi `Payment` đã tồn tại sẵn trong DB kèm `Payment.Method` (`Wallet` hoặc `Card`) và đủ 3 dòng `LedgerEntry` gốc (`EntryType.Charge`).
- Vì vậy `RefundAppService.RefundInsideTransactionAsync`:
  1. Khóa `"refund-key:" + idempotencyKey` và `"refund-payment:" + paymentId`, kiểm tra `RefundReceipt` để replay idempotent nếu trùng key + payload.
  2. Lấy danh sách `AccountId` từ `payment.Entries`, gọi `accounts.GetForUpdateAsync(accountIds, ct)`.
  3. Gọi **1 hàm domain chung** `PaymentSettlement.Refund(payment, locked)`: lấy đúng 3 dòng `Charge` gốc rồi **đảo dấu (`-e.Amount`)** để không bao giờ bị sai lệch nếu `DriverRate` về sau thay đổi. Nếu số dư `Driver` hoặc `Platform` không đủ để trừ hoàn → ném `PaymentRuleException("REFUND_INSUFFICIENT_FUNDS", ...)`.
  4. Chỉ khi `payment.Method == PaymentMethodType.Card` mới gọi thêm `cardGateway.RefundAsync(...)` để ghi bảng `fake_card_refunds`.
  5. Lưu `RefundReceipt` và commit toàn bộ (hoặc rollback toàn bộ nếu bất kỳ bước nào lỗi).

---

## Phần 2 — Payment Saga & Compensation Saga (`TripService` ↔ `PaymentService`)

### 2.1 Kiến trúc Orchestration Saga & Ranh giới trách nhiệm

SwiftRide áp dụng **Orchestration-based Saga** (không phải Choreography):
- **`TripService` là Orchestrator (Nhạc trưởng):** sở hữu bảng `dbo.PaymentSagas` (`PaymentSagaInstance`), trạng thái `Trip`, gửi lệnh (`ProcessPayment`, `RefundPayment`) qua Outbox, theo dõi timeout, gọi HTTP đối soát khi kết quả mù mờ và kích hoạt bồi thường (`Refund`).
- **`PaymentService` là Participant (Người thực thi):** nhận lệnh thu tiền/hoàn tiền từ RabbitMQ, thực thi nguyên tử với sổ cái và phát sự kiện kết quả (`PaymentSettled`, `PaymentFailed`, `PaymentRefunded`, `PaymentRefundFailed`) qua Outbox.
- **Quy tắc bất di bất dịch của hệ thống:**
  1. **Chưa thu tiền trước `dropoff`:** Không có bước Hold/Capture trước chuyến. Rider chọn phương thức ở `/confirm`, nhưng `ProcessPayment` chỉ phát sau khi tài xế bấm `dropoff`. Hủy chuyến trước `dropoff` không cần refund.
  2. **Timeout hoặc lỗi mạng KHÔNG phải là lý do để kết luận thất bại hay hoàn tiền:** Khi quá hạn chưa nhận được kết quả (hoặc Gateway thẻ trả `Unknown`), Saga chuyển sang `PaymentUncertain` và chủ động đối soát với `PaymentService` bằng `TripId`.
  3. **`TripClosed` nằm sau khi chốt kết quả thu tiền:** Chỉ khi Payment đã `Settled` (`Paid`) hoặc `Failed` (`PaymentFailed`), `TripService` mới ghi outbox `TripClosed` để `MatchingService` giải phóng tài xế về `Available`. Khi Admin duyệt Refund sau này, **không** phát lại `TripClosed`.

---

### 2.2 Vòng đời trạng thái `PaymentSagaState` & Sơ đồ tổng quan

7 trạng thái của `PaymentSagaInstance` (`src/TripService/TripService.Application/Sagas/PaymentSagaTransitions.cs`):

```mermaid
stateDiagram-v2
    [*] --> AwaitingPayment : Dropoff khởi tạo Saga + Outbox ProcessPayment
    AwaitingPayment --> Completed : PaymentSettled → Trip Paid + Outbox TripClosed
    AwaitingPayment --> Failed : PaymentFailed → Trip PaymentFailed + Outbox TripClosed
    AwaitingPayment --> PaymentUncertain : ProcessPaymentTimedOut (hết deadline)
    AwaitingPayment --> NeedsAttention : ManualReviewRequired

    PaymentUncertain --> Completed : PaymentSettled / Đối soát thấy SUCCEEDED
    PaymentUncertain --> Failed : PaymentFailed / Đối soát thấy FAILED
    PaymentUncertain --> NeedsAttention : ManualReviewRequired
    PaymentUncertain --> PaymentUncertain : Đối soát vẫn PENDING / chưa thấy Payment

    Completed --> Compensating : Admin duyệt Refund (đã xác minh Payment SUCCEEDED)
    NeedsAttention --> Completed : Admin/Staff đối soát thấy SUCCEEDED
    NeedsAttention --> Failed : Admin/Staff đối soát thấy FAILED
    NeedsAttention --> Compensating : Admin duyệt Refund lại (cùng reason & evidence)

    Compensating --> Compensated : PaymentRefunded / Đối soát thấy REFUNDED → Trip Refunded
    Compensating --> NeedsAttention : PaymentRefundFailed (từ chối xác định) → Trip RefundNeedsAttention
    Compensating --> Compensating : Quá hạn hoàn tiền (đặt RefundTimedOutAt, chờ đối soát)
```

> **Tính nhất quán dữ liệu (RowVersion + Unique Index):** Trong `PaymentSagaConfiguration.cs`, mỗi `Trip` có tối đa **1** `PaymentSagaInstance` (`TripId` và `CorrelationId` đều gắn `IsUnique()`), kèm cột `RowVersion` (`IsRowVersion()`) chống 2 worker/consumer ghi đè đồng thời. `PaymentSagaRepository` dùng chung `TripDbContext` với `TripRepository`, đảm bảo cập nhật Saga + `Trip` + `TripStatusHistory` + `OutboxMessages` + `ProcessedPaymentResults` commit trong **1 transaction SQL Server duy nhất**.

---

### 2.3 Luồng 1 — Thu tiền chuẩn sau `dropoff` (`Trip` → `Payment` → `Trip`)

```mermaid
sequenceDiagram
    autonumber
    actor Driver as Tài xế
    participant Trip as TripService (Orchestrator)
    participant TripOutbox as TripOutboxPublisher
    participant MQ as RabbitMQ
    participant Pay as PaymentService (Consumer + Factory)
    participant PayOutbox as PaymentOutboxPublisher
    participant Match as MatchingService

    Driver->>Trip: POST /trips/{id}/dropoff
    Trip->>Trip: Trip: PickedUp → DroppedOff → PaymentPending<br/>Tạo PaymentSaga (AwaitingPayment) + Outbox ProcessPayment
    TripOutbox->>MQ: Publish ProcessPayment (key: trip:{id}:payment:v1)
    MQ->>Pay: payment.process-payment (ProcessPaymentConsumer)
    Pay->>Pay: PaymentCommandProcessor + UnitOfWork<br/>Lock key & TripId → Factory chọn Wallet/Card<br/>Ghi Ledger + ProcessedMessage + Outbox (nếu có kết quả cuối)
    alt Kết quả là SUCCEEDED hoặc FAILED
        PayOutbox->>MQ: Publish PaymentSettled / PaymentFailed
        MQ->>Trip: trip.payment-settled / trip.payment-failed
        Trip->>Trip: TripPaymentResultHandler: check SHA-256 + CausationId<br/>Trip → Paid/PaymentFailed, Saga → Completed/Failed<br/>+ Outbox TripClosed + ProcessedPaymentResult
        TripOutbox->>MQ: Publish TripClosed
        MQ->>Match: matching.trip-closed → giải phóng Driver về Available
    else Card trả token test-card-unknown
        Pay->>Pay: Lưu Payment=PENDING + ProcessedMessage<br/>KHÔNG ghi Outbox kết quả cuối
        Note over Trip,Pay: Chờ Scheduler timeout & PaymentSagaReconciler đối soát
    end
```

**Chi tiết bảo vệ ở từng bước:**
1. **Khởi tạo idempotent tại `TripAppService.MarkDroppedOffAsync`:**
   - Nếu `trip.Status` đã là `PaymentPending`, `Paid` hoặc `PaymentFailed` → trả về ngay, không tạo thêm Saga hay `ProcessPayment`.
   - Deadline lấy từ `Trip:PaymentSagaDeadlineSeconds` (mặc định `120s`, hợp lệ `10..3600s` trong `.env` / `TripWorkflowOptions.cs`).
   - Đặt `IdempotencyKey = PaymentProtocol.TripPaymentKey(tripId)` (`"trip:{tripId:D}:payment:v1"`).
2. **Xử lý ở `PaymentService` (`ProcessPaymentConsumer` + `PaymentCommandProcessor`):**
   - `ProcessPaymentConsumer` kiểm tra metadata (`CorrelationId == TripId`, `OccurredAt`/`DeadlineAt` phải là UTC, `IdempotencyKey == PaymentProtocol.TripPaymentKey(TripId)`).
   - Gọi `PaymentCommandProcessor.HandleAsync`: tất cả chạy trong **1 transaction** của `UnitOfWork`:
     - Gọi `PaymentCheckoutService.CreateInsideTransactionAsync` (khóa advisory locks, gọi Factory/Strategy, ghi `Payment` + `LedgerEntries`).
     - Nếu `PaymentState.PENDING` (tức `test-card-unknown`): **chỉ ghi `ProcessedMessages`**, không tạo outbox `PaymentSettled`/`PaymentFailed`.
     - Nếu `SUCCEEDED` hoặc `FAILED`: ghi đồng thời `ProcessedMessages` và `OutboxMessages` (`PaymentSettled` hoặc `PaymentFailed` với `CausationId = command.EventId`).
3. **Nhận kết quả ở `TripService` (`TripPaymentResultHandler`):**
   - Tính SHA-256 `PayloadHash` toàn bộ event, kiểm tra bảng `ProcessedPaymentResults` theo `EventId`:
     - Đã xử lý cùng `TripId`, `EventType`, `PayloadHash` → return (idempotent).
     - Trùng `EventId` nhưng khác payload → ném `InvalidOperationException` (chống giả mạo / tái sử dụng `EventId`).
   - Đối chiếu `saga.ProcessPaymentEventId == message.CausationId` (chỉ fallback kiểm tra `RideCompleted` cho chuyến cũ không có Saga).
   - Chuyển `Trip` → `Paid` / `PaymentFailed`, chuyển Saga → `Completed` / `Failed`, gán `saga.PaymentId = paymentId`, và ghi thêm outbox `TripClosed` + `ProcessedPaymentResults` trong cùng transaction `PaymentSagaRepository.SaveChangesAsync`.

---

### 2.4 Luồng 2 — Xử lý Timeout & Đối soát khi kết quả mù mờ (`PaymentUncertain`)

Xảy ra khi `PaymentService` mất kết nối lâu hơn `PaymentSagaDeadlineSeconds`, worker Outbox bị dừng, hoặc thẻ trả `test-card-unknown` (`PENDING`):

```mermaid
sequenceDiagram
    participant Sched as PaymentSagaTimeoutScheduler (mỗi 5s)
    participant TripDb as SQL Server TripDb
    participant MQ as RabbitMQ
    participant TOC as ProcessPaymentTimedOutConsumer
    participant Recon as PaymentSagaReconciler (mỗi 15s)
    participant PayApi as PaymentService HTTP GET

    Sched->>TripDb: SELECT ... WITH (UPDLOCK, READPAST, ROWLOCK)<br/>WHERE State='AwaitingPayment' AND PaymentDeadlineAt <= NOW
    TripDb-->>Sched: Đánh dấu PaymentTimeoutEventId + Outbox ProcessPaymentTimedOut
    MQ->>TOC: trip.process-payment-timed-out
    TOC->>TripDb: Kiểm tra khớp EventId/Deadline/AwaitingPayment<br/>Chuyển Saga → PaymentUncertain
    loop Mỗi 15 giây (batch 50, round-robin)
        Recon->>PayApi: GET /payments/by-trip/{tripId}<br/>(Service JWT scope: payments:read)
        alt Payment = SUCCEEDED hoặc FAILED
            Recon->>TripDb: TripPaymentResultHandler.ReconcileAsync<br/>→ Chốt Paid/Failed + Completed/Failed + TripClosed
        else Payment vẫn PENDING hoặc 404 hoặc HTTP lỗi
            Recon->>Recon: Giữ nguyên PaymentUncertain, đợi chu kỳ sau
        end
    end
```

- **Chống nhiều instance Trip lập lịch trùng (`PaymentSagaTimeoutDispatcher.cs`):** dùng SQL Server `WITH (UPDLOCK, READPAST, ROWLOCK)` lấy batch `PaymentSaga:TimeoutBatchSize` (mặc định `50`) mỗi `PaymentSaga:TimeoutPollSeconds` (mặc định `5s`), gán `PaymentTimeoutEventId` và ghi `ProcessPaymentTimedOut` trong cùng transaction.
- **Chống timeout trễ (`ProcessPaymentTimedOutConsumer.cs`):** nếu `PaymentSettled` đã kịp về trước đưa Saga sang `Completed`, consumer kiểm tra thấy `saga.State != PaymentSagaState.AwaitingPayment` (hoặc lệch `ProcessPaymentEventId`/`DeadlineAt`) → log và **bỏ qua**, tuyệt đối không ghi đè ngược `Completed` về `PaymentUncertain`.
- **Đối soát chủ động (`PaymentSagaReconciler.cs`):** chạy nền mỗi `15s` (phân trang `offset` theo batch `50`), gọi `IPaymentClient.GetByTripAsync(tripId)` (gắn Service JWT ngắn hạn 2 phút từ `ServiceAuthorizationHandler` với `sub = "trip-service"`, `scope = "payments:read"`). Chỉ khi nhận được `SUCCEEDED` hoặc `FAILED` khớp `Method` và `Amount` của `TripFare` thì mới gọi `TripPaymentResultHandler.ReconcileAsync`.

---

### 2.5 Luồng 3 — Compensation Saga (Hoàn tiền có Admin duyệt)

Khi cần hoàn tiền cho một chuyến đã thu tiền thành công:

1. **Điều kiện & Endpoint kích hoạt (`TripsController.ApproveRefund` → `TripRefundCoordinator.ApproveAsync`):**
   - Route: `POST /trips/{id}/refund-approval` yêu cầu `[Authorize(Roles = "Admin")]`.
   - Body chỉ nhận reason code chuẩn trong `SagaRefundReasonCodes` (`INVALID_TRIP_CHARGE` hoặc `APPROVED_CUSTOMER_REFUND`) và `EvidenceReference` (mã hồ sơ hỗ trợ `<= 200` ký tự).
   - **Idempotent replay:** nếu Saga đang ở `Compensating` với đúng `reasonCode` và `evidenceReference` cũ → trả luôn `"RefundPending"`.
   - **Rule bảo toàn tài chính ("lỗi truyền tin không phải giấy phép hoàn tiền"):** `TripRefundCoordinator` chỉ chấp nhận khi Saga ở `Completed` (hoặc `NeedsAttention` thử lại đúng cùng `reasonCode` & `evidenceReference`), **và bắt buộc gọi HTTP `payments.GetByTripAsync(tripId)` xác minh bên Payment thực sự có bản ghi `Status == SUCCEEDED` khớp `PaymentId`, `TripId`, `Amount`, `Method`**.
   - Nếu hợp lệ: chuyển Saga → `Compensating`, `Trip` → `RefundPending`, lưu thông tin duyệt (`RefundApprovedBy`, `RefundApprovedAt`, `RefundDeadlineAt` mặc định `120s`), và ghi outbox `RefundPayment` với khóa cố định `PaymentProtocol.TripRefundKey(tripId)` (`"trip:{tripId:D}:refund:v1"`).

2. **Thực thi bên Payment (`RefundPaymentConsumer.cs`):**
   - Nhận `payment.refund-payment`, khóa advisory lock theo `IdempotencyKey` và `PaymentId`, kiểm tra `ProcessedMessages`.
   - Kiểm tra `Payment` tồn tại, khớp `TripId` và `Amount`; nếu sai → ghi `PaymentRefundFailed` (`PAYMENT_NOT_FOUND` hoặc `PAYMENT_MISMATCH`).
   - Gọi `RefundAppService.RefundInsideTransactionAsync(...)` (đảo đúng 3 dòng `CHARGE` gốc + hoàn gateway giả lập nếu `CARD` + lưu `RefundReceipt`), rồi ghi `ProcessedMessages` và `OutboxMessages` (`PaymentRefunded`).
   - **Nếu domain từ chối xác định** (`REFUND_NOT_ALLOWED` hoặc `REFUND_INSUFFICIENT_FUNDS` do Driver/Platform không đủ số dư, hoặc không tìm thấy payment): transaction thử hoàn tự động rollback toàn bộ thay đổi sổ cái, sau đó `RecordFailureAsync` mở transaction mới chỉ để lưu `ProcessedMessages` + outbox `PaymentRefundFailed`. *(Còn lỗi kết nối DB/hạ tầng sẽ ném ra ngoài để MassTransit retry).*

3. **Trip nhận kết quả & Xử lý khi Refund bị Timeout (`TripRefundResultHandler.cs` + `PaymentSagaReconciler.cs`):**
   - **`PaymentRefunded` về `trip.payment-refunded`:** đối chiếu `PayloadHash`, `RefundPaymentEventId == CausationId`, `PaymentId`, `Amount`, `ReasonCode` → chuyển Saga sang `Compensated`, `Trip` sang `Refunded`. (Không phát lại `TripClosed`).
   - **`PaymentRefundFailed` về `trip.payment-refund-failed`:** kiểm tra mã lỗi thuộc `SagaRefundFailureCodes` (`PAYMENT_NOT_FOUND`, `PAYMENT_MISMATCH`, `REFUND_NOT_ALLOWED`, `REFUND_INSUFFICIENT_FUNDS`) → chuyển Saga sang `NeedsAttention` (lưu `RefundFailureCode`), `Trip` sang `RefundNeedsAttention`. Sau khi Admin xử lý xong nguyên nhân (ví dụ nạp thêm số dư cho tài xế), có thể gọi lại `POST /trips/{id}/refund-approval` với đúng `reasonCode` & `evidenceReference` cũ; `RefundPayment` mới vẫn tái sử dụng key `trip:{id}:refund:v1`.
   - **Refund Timeout (`Compensating` quá `RefundDeadlineAt`):** `PaymentSagaTimeoutDispatcher` chỉ đánh dấu cột `RefundTimedOutAt = now` (tuyệt đối không tự bịa ra `PaymentRefundFailed`). Sau đó `PaymentSagaReconciler.ReconcileRefundAsync` mỗi `15s` gọi HTTP:
     1. `GET /payments/by-trip/{tripId}` kiểm tra `payment.Status == REFUNDED` và đúng `payment.Id == saga.PaymentId`.
     2. `GET /payments/refunds/by-key/{key}` (`PaymentProtocol.TripRefundKey(tripId)`) kiểm tra receipt `Status == REFUNDED`, đúng `PaymentId` và đúng `ReasonCode` của lệnh đã duyệt.
     Nếu khớp đủ cả hai → gọi `TripRefundResultHandler.ReconcileAsync` chốt `Refunded` / `Compensated`.

---

### 2.6 Tổng hợp Contracts & Hàng đợi RabbitMQ liên quan

| Hàng đợi (`QueueNames`) | Event / Command | Chiều đi & Ý nghĩa |
|---|---|---|
| `payment.process-payment` | `ProcessPayment` | Trip Saga → Payment (thu tiền sau `dropoff`, key `trip:{id}:payment:v1`) |
| `payment.ride-completed` | `RideCompleted` | Consumer tương thích luồng cũ (dùng chung `PaymentCommandProcessor`) |
| `trip.process-payment-timed-out` | `ProcessPaymentTimedOut` | Trip Timeout Dispatcher → Trip Consumer (chuyển `AwaitingPayment` → `PaymentUncertain`) |
| `trip.payment-settled` | `PaymentSettled` | Payment → Trip Saga (thu thành công → `Paid` + `Completed` + phát `TripClosed`) |
| `trip.payment-failed` | `PaymentFailed` | Payment → Trip Saga (thất bại xác định → `PaymentFailed` + `Failed` + phát `TripClosed`) |
| `matching.trip-closed` | `TripClosed` | Trip → Matching (giải phóng tài xế khi chuyến đã chốt kết quả thanh toán) |
| `payment.refund-payment` | `RefundPayment` | Trip Refund Coordinator → Payment (lệnh hoàn tiền sau khi Admin duyệt, key `trip:{id}:refund:v1`) |
| `trip.payment-refunded` | `PaymentRefunded` | Payment → Trip Saga (hoàn thành công → `Refunded` + `Compensated`) |
| `trip.payment-refund-failed` | `PaymentRefundFailed` | Payment → Trip Saga (từ chối xác định → `RefundNeedsAttention` + `NeedsAttention`) |

---

## Phần 3 — Bản đồ đọc code theo thứ tự & Câu hỏi vấn đáp thường gặp

### 3.1 Thứ tự đọc code để nắm trọn 2 phần

**Đọc Payment Factory (+ Strategy + Double-Entry):**
1. [PaymentMethodProcessorFactory.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/PaymentMethodProcessorFactory.cs) — bộ chọn strategy từ DI.
2. [WalletPaymentProcessor.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/WalletPaymentProcessor.cs) & [CardPaymentProcessor.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/CardPaymentProcessor.cs) — hai chiến lược xử lý thanh toán.
3. [FakeCardAuthorizationGateway.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/FakeCardAuthorizationGateway.cs) — giả lập thẻ (`Approved` / `Declined` / `Unknown`).
4. [PaymentSettlement.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Domain/Services/PaymentSettlement.cs) & [MoneyRules.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Domain/Rules/MoneyRules.cs) — sổ cái kép 3 dòng tổng bằng `0` và chia tiền `DriverRate`.
5. [PaymentCheckoutService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/PaymentCheckoutService.cs) & [RefundAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Application/Services/RefundAppService.cs) — điểm gọi checkout và refund.
6. [PaymentRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Repositories/PaymentRepository.cs), [AccountRepository.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Repositories/AccountRepository.cs) & [UnitOfWork.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Repositories/UnitOfWork.cs) — khóa chống trùng, khóa chống deadlock và transaction.

**Đọc Payment & Refund Saga:**
1. [TripAppService.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Services/TripAppService.cs#L278-L321) (`MarkDroppedOffAsync`) — điểm khởi tạo `PaymentSagaInstance` + outbox `ProcessPayment`.
2. [PaymentSagaInstance.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/PaymentSagaInstance.cs) & [PaymentSagaTransitions.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/PaymentSagaTransitions.cs) — thực thể Saga và bảng chuyển trạng thái thuần.
3. [ProcessPaymentConsumer.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/ProcessPaymentConsumer.cs) & [RideCompletedConsumer.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/RideCompletedConsumer.cs) (`PaymentCommandProcessor`) — phía Payment xử lý lệnh Saga + `Unknown` (`PENDING`).
4. [TripPaymentResultHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Services/TripPaymentResultHandler.cs) & [PaymentResultConsumers.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Messaging/PaymentResultConsumers.cs) — Trip nhận `PaymentSettled`/`PaymentFailed`, chốt chuyến và phát `TripClosed`.
5. [PaymentSagaTimeoutScheduler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Sagas/PaymentSagaTimeoutScheduler.cs), [ProcessPaymentTimedOutConsumer.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Messaging/ProcessPaymentTimedOutConsumer.cs) & [PaymentSagaReconciler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Infrastructure/Sagas/PaymentSagaReconciler.cs) — scheduler timeout + đối soát HTTP sang Payment.
6. [TripRefundCoordinator.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/TripRefundCoordinator.cs), [RefundPaymentConsumer.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/PaymentService/PaymentService.Infrastructure/Messaging/RefundPaymentConsumer.cs) & [TripRefundResultHandler.cs](file:///e:/KienTrucPhanMem/SwiftRide/src/TripService/TripService.Application/Sagas/TripRefundResultHandler.cs) — luồng Admin duyệt refund và xử lý kết quả hoàn tiền.

---

### 3.2 Câu hỏi vấn đáp trọng tâm

1. **Hỏi: Tại sao `PaymentService` dùng cả Factory lẫn Strategy? Sau này thêm MoMo/VNPay thì sửa ở đâu?**
   - **Đáp:** Strategy (`IPaymentMethodProcessor`) tách riêng thuật toán xử lý từng phương thức (`WalletPaymentProcessor` dùng ví nội bộ, `CardPaymentProcessor` gọi cổng thẻ và có trạng thái `Unknown`). Factory (`PaymentMethodProcessorFactory`) gom tất cả `IEnumerable<IPaymentMethodProcessor>` từ DI để `PaymentCheckoutService` tra cứu bằng `factory.For(method)`. Thêm phương thức mới chỉ cần thêm 1 class implement `IPaymentMethodProcessor` và đăng ký DI (tuân thủ **OCP**), không sửa `PaymentCheckoutService`.
2. **Hỏi: Tại sao `Refund` không dùng Factory như `Checkout`?**
   - **Đáp:** Khi hoàn tiền, giao dịch gốc đã có 3 dòng `LedgerEntry` (`Charge`) lưu sẵn trong DB. `PaymentSettlement.Refund` chỉ việc đảo dấu chính xác 3 bút toán gốc đó (để giữ nguyên tỷ lệ `DriverRate` tại thời điểm thu tiền), và `RefundAppService` chỉ kiểm tra thêm `if (payment.Method == Card)` để ghi nhận hoàn tiền ở gateway giả lập.
3. **Hỏi: Nếu `CardToken = "test-card-unknown"` thì điều gì xảy ra từng bước?**
   - **Đáp:** `CardPaymentProcessor` gọi `payment.BeginAttempt()` (giữ `PENDING`); `PaymentCommandProcessor` lưu `ProcessedMessages` nhưng **không** phát `PaymentSettled`/`PaymentFailed`. Trip giữ `PaymentPending`, Saga giữ `AwaitingPayment` tới khi quá `PaymentSagaDeadlineSeconds` → `PaymentSagaTimeoutScheduler` phát `ProcessPaymentTimedOut` → Saga chuyển `PaymentUncertain` → `PaymentSagaReconciler` gọi `GET /payments/by-trip/{tripId}` mỗi `15s` để kiểm tra lại mà không tự coi là lỗi hay tự hoàn tiền.
4. **Hỏi: Nếu `PaymentSettled` về trước đúng tích tắc `ProcessPaymentTimedOut` chạy tới thì sao?**
   - **Đáp:** Nhờ `RowVersion` trên `PaymentSagas` và kiểm tra trạng thái trong `ProcessPaymentTimedOutConsumer` (`if (saga.State != PaymentSagaState.AwaitingPayment) return;`), timeout đến muộn sẽ bị bỏ qua an toàn, không làm `Completed` tụt ngược về `PaymentUncertain`.
5. **Hỏi: Tại sao `TripRefundCoordinator` phải gọi HTTP `GET /payments/by-trip/{tripId}` dù `PaymentSagas` đã lưu `State = Completed` và `PaymentId`?**
   - **Đáp:** Nguyên tắc đối soát kép trước khi xuất tiền: xác nhận trực tiếp từ hệ thống nguồn (`PaymentService`) rằng khoản thu vẫn đang ở `SUCCEEDED` và khớp `PaymentId`, `TripId`, `Amount`, `Method` (kể cả khi `Trip` bị lệch trạng thái hoặc có thao tác can thiệp trước đó). Ngoài ra refund bắt buộc `Admin` duyệt và chỉ phát lệnh qua `RefundPayment` với idempotency key cố định `trip:{id}:refund:v1`.
6. **Hỏi: Khi hoàn tiền thất bại vì tài xế đã rút hết tiền (`REFUND_INSUFFICIENT_FUNDS`), transaction xử lý thế nào?**
   - **Đáp:** Lần chạy trong `RefundPaymentConsumer` ném `PaymentRuleException("REFUND_INSUFFICIENT_FUNDS")` làm `UnitOfWork` **rollback** sạch mọi thay đổi trên `Accounts`/`LedgerEntries`/`RefundReceipts`; sau đó khối `catch` gọi `RecordFailureAsync` mở **transaction mới** chỉ để lưu checkpoint `ProcessedMessages` và outbox `PaymentRefundFailed`. Phía Trip nhận event sẽ đưa Saga sang `NeedsAttention` và `Trip` sang `RefundNeedsAttention` (không báo khách đã hoàn tiền).
