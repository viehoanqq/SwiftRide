# Hướng dẫn Chạy Test & Đọc Hiểu 1 Test — SwiftRide

> **Mục tiêu:** Toàn bộ bộ kiểm thử đã được tinh gọn còn **10 file cốt lõi (123 test cases)** phủ đủ cả 3 service nghiệp vụ (`MatchingService`, `PaymentService`, `TripService`). Toàn bộ test chạy hoàn toàn trên RAM (**không cần Docker/DB ngoài**), cho kết quả **`0 Failed` — `0 Skipped`** trong vài giây để bạn tự tin demo khi chấm đồ án.

---

## Mục lục

1. [Danh sách 10 file test hiện có](#1-danh-sách-10-file-test-hiện-có)
2. [Hướng dẫn chạy Test](#2-hướng-dẫn-chạy-test)
3. [Hướng dẫn đọc hiểu cấu trúc 1 file Test xUnit](#3-hướng-dẫn-đọc-hiểu-cấu-trúc-1-file-test-xunit)
4. [Đi sâu từng dòng 3 test mẫu đại diện](#4-đi-sâu-từng-dòng-3-test-mẫu-đại-diện)
5. [Bảng tra nhanh khi thầy/cô hỏi chứng minh chức năng bằng Test](#5-bảng-tra-nhanh-khi-thầycô-hỏi-chứng-minh-chức-năng-bằng-test)

---

## 1. Danh sách 10 file test hiện có

| Project | File Test | Số test hiện tại | Nội dung kiểm thử chính |
|---|---|---:|---|
| **`MatchingService.Tests`** | `tests/MatchingService.Tests/PricingTests.cs` | 29 (cả project) | Strategy Pattern (`StandardPricing`, `SurgePricing`, `PromoPricing`), Selector & validate biên tham số |
| | `tests/MatchingService.Tests/Services/QuoteAppServiceTests.cs` | ↳ gộp chung | Tính báo giá, áp `PromoCode` (`GIAM20`, `SWIFTRIDE20`, `GIAM10`, `GIAM50`), mã sai & ưu tiên `Surge` |
| | `tests/MatchingService.Tests/Services/MatchAppServiceTests.cs` | ↳ gộp chung | Tìm tài xế gần nhất, bỏ qua `ExcludeDriverIds`, kiểm tra tọa độ & bán kính hợp lệ |
| **`PaymentService.Tests`** | `tests/PaymentService.Tests/PaymentRulesTests.cs` | 51 (cả project) | Chia tiền `MoneyRules.Split` (80/20 không lệch xu) & vòng đời trạng thái `Payment` (`WALLET`/`CARD`/`Refund`) |
| | `tests/PaymentService.Tests/PaymentSettlementTests.cs` | ↳ gộp chung | Sổ cái kép (Double-Entry Ledger) 3 bút toán tổng `= 0` và `Refund` đảo đúng bút toán `CHARGE` gốc |
| | `tests/PaymentService.Tests/PaymentReadApiTests.cs` | ↳ gộp chung | API HTTP thật + Policy phân quyền JWT (`Rider`, `Driver`, `payments:read`, `payments:create`, `payments:refund`, `wallets:register`) |
| **`TripService.Tests`** | `tests/TripService.Tests/Domain/TripPaymentStateTests.cs` | 43 (cả project) | State Pattern giai đoạn thanh toán (`PaymentPending` → `Paid`/`PaymentFailed`), idempotent replay, chống ghi đè |
| | `tests/TripService.Tests/Services/TripCreateAndCurrentTests.cs` | ↳ gộp chung | Tạo chuyến `POST /trips` (`Requested` + outbox `QuoteRequested`), chuẩn hóa `PromoCode`, chặn đặt trùng chuyến |
| | `tests/TripService.Tests/Services/TripConfirmTests.cs` | ↳ gộp chung | Xác nhận `POST /trips/{id}/confirm`: check số dư ví `WALLET`, yêu cầu `CardToken` cho `CARD`, hết hạn `QUOTE_EXPIRED` |
| | `tests/TripService.Tests/Services/PaymentSagaTransitionsTests.cs` | ↳ gộp chung | Bảng chuyển trạng thái Payment & Refund Saga (`PaymentUncertain`, `Compensating`, `Compensated`, `NeedsAttention`) |

---

## 2. Hướng dẫn chạy Test

### Lưu ý trước khi chạy
- **Không cần bật Docker** (SQL Server, Postgres, MongoDB, RabbitMQ) để chạy bộ 123 test này.
- **Nếu các API đang chạy bằng `.\3-run-services.ps1`:** nên chạy `.\stop-services.ps1` trước khi build/test để tránh lỗi `MSB3021` khóa file `.dll` đang chạy nền.

### Các lệnh PowerShell tại thư mục gốc `SwiftRide\`

```powershell
# 1. Chạy toàn bộ test của cả Solution (cách chuẩn nhất để demo)
dotnet test SwiftRide.sln
```

Nếu muốn chạy nhanh từng project hoặc lọc riêng 1 bài test:

```powershell
# 2. Chạy riêng từng service
dotnet test tests/MatchingService.Tests/MatchingService.Tests.csproj
dotnet test tests/PaymentService.Tests/PaymentService.Tests.csproj
dotnet test tests/TripService.Tests/TripService.Tests.csproj

# 3. In chi tiết tên từng test case pass/fail ra màn hình
dotnet test SwiftRide.sln --logger "console;verbosity=detailed"

# 4. Chạy lọc đúng 1 class hoặc 1 hàm test (ví dụ lúc bảo vệ muốn chạy riêng bài Pricing)
dotnet test SwiftRide.sln --filter "FullyQualifiedName~PricingTests"
dotnet test SwiftRide.sln --filter "FullyQualifiedName~PaymentSettlementTests"
dotnet test SwiftRide.sln --filter "FullyQualifiedName~PaymentSagaTransitionsTests"
```

### Kết quả chuẩn khi chạy thành công

Khi gõ `dotnet test SwiftRide.sln`, ở cuối mỗi project sẽ hiện tương tự:

```text
Passed!  - Failed:     0, Passed:    29, Skipped:     0, Total:    29, Duration: 827 ms - MatchingService.Tests.dll (net10.0)
Passed!  - Failed:     0, Passed:    51, Skipped:     0, Total:    51, Duration: 13 s - PaymentService.Tests.dll (net10.0)
Passed!  - Failed:     0, Passed:    43, Skipped:     0, Total:    43, Duration: 920 ms - TripService.Tests.dll (net10.0)
```

> **Hoặc chạy bằng giao diện IDE (Visual Studio / VS Code):**
> - **Visual Studio:** Bấm menu `Test` → `Test Explorer` (hoặc `Ctrl + E, T`) → Bấm nút **Run All Tests** (hình tam giác xanh lá) → thấy toàn bộ icon tích xanh ở 3 project.
> - **VS Code:** Mở biểu tượng bình thí nghiệm **Testing** ở thanh bên trái → bấm nút Play để chạy từng file hoặc từng hàm test ngay trong editor.

---

## 3. Hướng dẫn đọc hiểu cấu trúc 1 file Test xUnit

Tất cả các file test trong đồ án đều dùng framework **xUnit** + thư viện giả lập **Moq** (và **WebApplicationFactory** ở `PaymentReadApiTests`). Khi mở bất kỳ file test nào, bạn chỉ cần đọc theo **4 khái niệm** dưới đây:

### 3.1 `[Fact]` vs `[Theory]`
- **`[Fact]`**: Test chạy **1 lần duy nhất** với một bộ dữ liệu cố định.
- **`[Theory]` + `[InlineData(...)]`**: Chạy **cùng 1 hàm test nhiều lần**, mỗi dòng `[InlineData(...)]` là một kịch bản đầu vào + kết quả kỳ vọng. Cách này giúp không bị lặp code test.

### 3.2 Cấu trúc 3 phần **Arrange – Act – Assert (AAA)**
Mỗi hàm test luôn chia thành 3 nhịp rõ ràng:
1. **Arrange (Chuẩn bị):** Tạo đối tượng giả, tạo dữ liệu đầu vào (`Trip`, `PricingParameters`, `CreateTripRequest`...) và cài đặt hành vi cho Mock nếu cần.
2. **Act (Thực thi):** Gọi đúng 1 hàm nghiệp vụ cần kiểm tra (vd: `await _service.ConfirmAsync(...)`, `MoneyRules.Split(...)`, `await client.PostAsJsonAsync(...)`).
3. **Assert (Kiểm chứng):** Dùng `Assert.Equal`, `Assert.Throws`, `Assert.Single`, `Verify(...)` để khẳng định kết quả trả về, trạng thái mới, hoặc lỗi ném ra có đúng kỳ vọng không.

### 3.3 `Mock<T>` (`Setup` và `Verify`) là gì?
Ví dụ `TripAppService` cần `ITripRepository` để đọc/lưu SQL Server và `IPaymentClient` để hỏi số dư sang `PaymentService`. Trong Unit Test ta không muốn phụ thuộc DB/HTTP thật nên dùng **Moq** tạo đối tượng giả `new Mock<ITripRepository>()`:
- **`.Setup(...)`**: *Dạy trước cho đồ giả biết khi bị gọi thì trả về gì* (vd: *"Nếu ai gọi `GetByIdAsync(trip.Id)` thì trả về biến `trip` này"*).
- **`.Verify(..., Times.Once)` / `Times.Never`**: *Kiểm tra sau khi chạy xem code thật có gọi đúng hàm đó không* (vd: *"Ví thiếu tiền thì tuyệt đối KHÔNG được gọi `SaveChangesAsync()` và KHÔNG được ghi `AddOutboxEvent`"*).

### 3.4 `WebApplicationFactory<Program>` là gì?
Dùng riêng ở [PaymentReadApiTests.cs](file:///e:/KienTrucPhanMem/SwiftRide/tests/PaymentService.Tests/PaymentReadApiTests.cs): nó khởi tạo chính pipeline ASP.NET Core thật của `PaymentService.Api` (gồm Authentication JWT, Authorization Policies, Routing, Controller, Validation) ngay trong RAM và cung cấp `HttpClient` để bắn HTTP `GET`/`POST`/`PUT` thật, chỉ thay DB repositories bằng `Mock`.

---

## 4. Đi sâu từng dòng 3 test mẫu đại diện

Dưới đây là 3 mẫu test từ **Dễ → Trung bình → Nâng cao** để bạn đọc một lần là biết cách giải thích bất kỳ test nào trong đồ án.

### Mẫu 1 (Cơ bản — `[Theory]`): `SelectAndCalculate_ReturnExpectedPrice` trong `PricingTests.cs`

File: `tests/MatchingService.Tests/PricingTests.cs`

```csharp
[Theory]
[InlineData(1.0, 1.0, "Standard", 71500)]
[InlineData(1.5, 1.0, "Surge", 104500)]
[InlineData(1.0, 0.8, "Promo", 57200)]
[InlineData(1.5, 0.8, "Surge", 104500)]
public void SelectAndCalculate_ReturnExpectedPrice(
    double surge,
    double discount,
    string expectedName,
    int expectedPrice)
{
    // 1. Arrange: ghép tham số S (surge) và Eta (giảm giá) vào cấu hình chuẩn
    var parameters = DefaultParameters with
    {
        S = (decimal)surge,
        Eta = (decimal)discount
    };

    // 2. Act: cho Selector chọn Strategy rồi tính giá với d = 5 km, t = 10 phút
    var strategy = CreateSelector().Select(parameters);
    var price = strategy.Calculate(5, 10, parameters);

    // 3. Assert: kiểm tra tên Strategy được chọn và số tiền tính ra
    Assert.Equal(expectedName, strategy.Name);
    Assert.Equal((decimal)expectedPrice, price);
}
```

**Cách đọc & giải thích:**
- Test này chạy **4 lần** ứng với 4 dòng `[InlineData]`.
- `DefaultParameters` là `(Cd=10000, Ct=1000, S=1, Cm=5000, Eta=1, Tax=0.1)`. Với `d = 5 km`, `t = 10 phút`, giá gốc trước thuế là `65.000đ`, có thuế 10% là `71.500đ`.
- Đặc biệt ở dòng thứ 4 `(1.5, 0.8, "Surge", 104500)`: dù `Eta = 0.8`, vì `S = 1.5 > 1` nên `PricingStrategySelector` chọn **`SurgePricing`**, và `SurgePricing` **không áp dụng giảm giá** nên kết quả là `104.500đ` chứ không bị giảm thành `83.600đ`.

---

### Mẫu 2 (Trung bình — `Mock` + Outbox): `WalletBalance_MustCoverStoredFare` trong `TripConfirmTests.cs`

File: `tests/TripService.Tests/Services/TripConfirmTests.cs`

```csharp
[Theory]
[InlineData(49999, false)]
[InlineData(50000, true)]
public async Task WalletBalance_MustCoverStoredFare(decimal balance, bool accepted)
{
    // Arrange: tạo 1 chuyến Quoted có giá cước 50.000đ
    var trip = CreateSampleQuotedTrip(Guid.NewGuid());
    var quotedAt = trip.Fare!.QuotedAt;
    _mockTripRepo.Setup(r => r.GetByIdAsync(trip.Id)).ReturnsAsync(trip);
    _payment.Setup(p => p.GetRiderBalanceAsync(trip.RiderId, It.IsAny<CancellationToken>()))
        .ReturnsAsync(new SwiftRide.Contracts.Payments.WalletBalanceResponse(trip.RiderId, balance));

    if (accepted)
        // Act & Assert khi ví = 50.000 (>= 50.000): chuyển sang FindingDriver
        Assert.Equal("FindingDriver", (await _service.ConfirmAsync(trip.Id, trip.RiderId, new(true, "WALLET"))).Status);
    else
    {
        // Act & Assert khi ví = 49.999 (< 50.000): ném ConflictException INSUFFICIENT_FUNDS
        var ex = await Assert.ThrowsAsync<ConflictException>(() => _service.ConfirmAsync(trip.Id, trip.RiderId, new(true, "WALLET")));
        Assert.Equal("INSUFFICIENT_FUNDS", ex.Code);
        Assert.Equal(TripStatus.Quoted, trip.Status);
        Assert.Equal(FareStatus.Pending, trip.Fare.Status);
        _mockTripRepo.Verify(r => r.SaveChangesAsync(), Times.Never);
        _mockTripRepo.Verify(r => r.AddOutboxEvent(It.IsAny<SwiftRide.Contracts.Events.IIntegrationEvent>()), Times.Never);
    }
    // Dù bị từ chối hay thành công, mốc thời gian hết hạn báo giá QuotedAt không bị reset
    Assert.Equal(quotedAt, trip.Fare.QuotedAt);
}
```

**Cách đọc & giải thích:**
- Test kiểm tra đúng biên `49.999đ` vs `50.000đ` cho giá chuyến `50.000đ` khi Rider chọn thanh toán `WALLET`.
- Nhờ `_mockTripRepo.Verify(..., Times.Never)`, test chứng minh rằng khi thiếu tiền, chuyến giữ nguyên ở `Quoted`, **không ghi DB** và **không phát `MatchRequested` sang Matching**.
- Dòng cuối `Assert.Equal(quotedAt, trip.Fare.QuotedAt)` đảm bảo Rider không thể "lách luật" bằng cách bấm confirm thất bại liên tục để reset lại thời hạn báo giá.

---

### Mẫu 3 (Nâng cao — HTTP API & JWT Policy): `Policies_UseVerifiedCallerAndKeepRefundInternal` trong `PaymentReadApiTests.cs`

File: `tests/PaymentService.Tests/PaymentReadApiTests.cs`

```csharp
[Theory]
[InlineData("Rider", "id", 200)]
[InlineData("Driver", "id", 403)]
...
[InlineData("service-create", "refund", 403)]
[InlineData("service-refund", "refund", 200)]
[InlineData("Rider", "refund", 403)]
[InlineData("anonymous", "wallet", 401)]
public async Task Policies_UseVerifiedCallerAndKeepRefundInternal(string identity, string endpoint, int expected)
{
    // 1. Arrange: khởi tạo PaymentService thật trong RAM qua WebApplicationFactory
    using var app = new PaymentReadFactory();
    using var client = app.CreateClient();
    if (identity != "anonymous")
        client.DefaultRequestHeaders.Authorization = new("Bearer", app.Token(identity));

    var path = endpoint switch {
        "id" => $"/payments/{app.PaymentId}",
        "trip" => $"/payments/by-trip/{app.TripId}",
        "refund" => $"/payments/{app.PaymentId}/refund",
        _ => "/wallets/me"
    };
    client.DefaultRequestHeaders.Add(PaymentProtocol.IdempotencyHeader, "refund-test");

    // 2. Act: gửi HTTP request thật (kèm JWT giả lập do test ký)
    using var response = endpoint == "refund"
        ? await client.PostAsJsonAsync(path, new RefundPaymentRequest("Customer request"))
        : await client.GetAsync(path);

    // 3. Assert: kiểm tra HTTP Status Code (200 / 401 / 403) và đúng service được gọi hay bị chặn
    Assert.Equal((HttpStatusCode)expected, response.StatusCode);
    ...
}
```

**Cách đọc & giải thích:**
- `app.Token(identity)` ký một JWT Bearer hợp lệ theo cấu hình test (`"payment-tests"`):
  - Nếu `identity == "Rider"` → claim `sub = UserId`, `role = "Rider"`.
  - Nếu `identity == "service-refund"` → claim `sub = "trip-service"`, `scope = "payments:refund"`.
  - Nếu `identity == "anonymous"` → không gắn header `Authorization`.
- Request đi qua toàn bộ middleware `Authentication` → `Authorization` (`PaymentSecurity`) → `PaymentsController`:
  - Gọi `/payments/{id}/refund`: chỉ `"service-refund"` được `200 OK`; `"service-create"` (sai scope) hoặc `"Rider"` / `"Driver"` (user thường) đều bị chặn `403 Forbidden`.
  - Nếu không có token (`"anonymous"`) → trả `401 Unauthorized` (do `JwtAuthenticationExtensions` xử lý `OnChallenge`).

---

## 5. Bảng tra nhanh khi thầy/cô hỏi chứng minh chức năng bằng Test

| Khi thầy/cô hỏi về... | Mở file test này | Giải thích ngắn |
|---|---|---|
| **Strategy Pattern tính giá & PromoCode** | `tests/MatchingService.Tests/PricingTests.cs`<br>`tests/MatchingService.Tests/Services/QuoteAppServiceTests.cs` | Test đủ 3 chiến lược (`Standard`, `Surge`, `Promo`), ưu tiên `Surge`, và mã giảm giá `GIAM20`/`SWIFTRIDE20`. |
| **Tìm tài xế gần nhất & loại trừ tài xế đã từ chối** | `tests/MatchingService.Tests/Services/MatchAppServiceTests.cs` | Test `FindNearestAvailableAsync` nhận đúng `ExcludeDriverIds`, chặn tọa độ/bán kính sai. |
| **Chia tiền 80/20 không lệch 1 xu & quy tắc Payment** | `tests/PaymentService.Tests/PaymentRulesTests.cs` | Test các số lẻ như `10.03` → `8.02 + 2.01`, `0.01` → `0.01 + 0`, ví thiếu tiền, không refund 2 lần. |
| **Sổ cái kép (Double-Entry Ledger) & Refund** | `tests/PaymentService.Tests/PaymentSettlementTests.cs` | Test Charge tạo 3 bút toán, Refund tạo thêm 3 bút toán đảo dấu đưa số dư về `0` (6 entries). |
| **Bảo mật JWT, RBAC & Scope giữa các service** | `tests/PaymentService.Tests/PaymentReadApiTests.cs` | Test API HTTP thật chặn `401` khi thiếu token, chặn `403` khi sai `role`/`scope`, chỉ cho user sở hữu xem. |
| **State Pattern của Trip** | `tests/TripService.Tests/Domain/TripPaymentStateTests.cs` | Test chuyển trạng thái thanh toán, chống chuyển trước `dropoff`, chống ghi đè trạng thái `Paid`. |
| **Đặt chuyến, kiểm tra ví trước confirm & hết hạn báo giá** | `tests/TripService.Tests/Services/TripCreateAndCurrentTests.cs`<br>`tests/TripService.Tests/Services/TripConfirmTests.cs` | Test tạo chuyến ghi outbox `QuoteRequested`, confirm `WALLET` check số dư + giữ nguyên `QuotedAt`, `QUOTE_EXPIRED`. |
| **Payment Saga Timeout & Admin Refund Saga** | `tests/TripService.Tests/Services/PaymentSagaTransitionsTests.cs` | Test timeout sang `PaymentUncertain` (không tự coi là fail), Admin refund sang `Compensating` → `Compensated`/`NeedsAttention`. |
