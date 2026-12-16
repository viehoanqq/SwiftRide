<div align="center">

# SwiftRide

### Nền tảng đặt xe công nghệ theo kiến trúc Microservices

Đồ án môn **Kiến trúc Phần mềm** — Khoa Công nghệ Thông tin, **Trường Đại học Sài Gòn**

Học kỳ I, Năm học 2026–2027

[![GitHub Actions CI](https://github.com/viehoanqq/SwiftRide/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/viehoanqq/SwiftRide/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![React 19](https://img.shields.io/badge/React-19-149eca?logo=react)](https://react.dev/)
[![Docker Compose](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)](https://docs.docker.com/compose/)
[![GitHub stars](https://img.shields.io/github/stars/viehoanqq/SwiftRide?style=social)](https://github.com/viehoanqq/SwiftRide)

[![Mở bản demo](https://img.shields.io/badge/Live%20Demo-SwiftRide-3157A4?style=for-the-badge)](https://swiftride.hoangnv.id.vn)

</div>

## Giới thiệu

SwiftRide mô phỏng quy trình đặt xe từ báo giá, ghép tài xế, theo dõi chuyến đi đến thanh toán và hoàn tiền. Dự án tập trung minh họa **ranh giới microservice**, quyền sở hữu dữ liệu, giao tiếp đồng bộ/bất đồng bộ và các design pattern trong một hệ thống phân tán.

Trang chủ cung cấp liên kết Swagger, tài khoản demo, trạng thái health và log. Nghiệp vụ API có thể được thử trực tiếp qua Swagger hoặc Postman.

## Kiến trúc Microservices

Mọi request từ client đi qua **API Gateway dùng YARP**. Bốn service nghiệp vụ triển khai độc lập, áp dụng Clean Architecture và sở hữu dữ liệu riêng.

| Thành phần | Cổng local | Dữ liệu sở hữu | Trách nhiệm |
|---|---:|---|---|
| API Gateway | `5000` | — | Định tuyến API, tổng hợp Swagger và health check |
| Identity Service | `5004` | SQL Server `UserDb` | Đăng ký/đăng nhập, JWT, tài khoản và vai trò |
| Trip Service | `5001` | SQL Server `TripDb` | Báo giá/chuyến đi, vòng đời chuyến và điều phối payment/refund saga |
| Matching Service | `5002` | MongoDB `MatchDb` | Báo giá, chiến lược giá và tìm tài xế gần nhất |
| Payment Service | `5003` | PostgreSQL `PayDb` | Ví, thanh toán, sổ cái và hoàn tiền |
| Frontend | `5173` | — | React + Vite cho Rider, Driver và Admin |

Giao tiếp kết hợp **REST đồng bộ** cho thao tác cần kết quả tức thời (như quote/matching) và **RabbitMQ + MassTransit** cho sự kiện, đồng bộ trạng thái và xử lý thanh toán. Transactional Outbox ghi sự kiện cùng transaction dữ liệu của service phát; consumer xử lý idempotent để hỗ trợ retry.

```mermaid
flowchart LR
    Client[React / Postman] --> Gateway[API Gateway - YARP]
    Gateway --> Identity[Identity Service]
    Gateway --> Trip[Trip Service]
    Gateway --> Matching[Matching Service]
    Gateway --> Payment[Payment Service]
    Identity --> UserDb[(SQL Server - UserDb)]
    Trip --> TripDb[(SQL Server - TripDb)]
    Matching --> MatchDb[(MongoDB - MatchDb)]
    Payment --> PayDb[(PostgreSQL - PayDb)]
    Identity -. Outbox / events .-> Broker[RabbitMQ]
    Trip -. Outbox / Saga .-> Broker
    Matching -. events .-> Broker
    Payment -. Outbox / events .-> Broker
```

### Design patterns và quyết định kiến trúc

| Pattern / kiến trúc | Áp dụng trong SwiftRide |
|---|---|
| **API Gateway** | YARP tạo cổng vào tập trung và tổng hợp API docs/health. |
| **Clean Architecture** | Mỗi service tách Domain, Application, Infrastructure và API; nghiệp vụ không phụ thuộc trực tiếp database hay broker. |
| **Strategy** | `PricingStrategySelector` chọn Standard, Surge hoặc Promo để tính giá. |
| **Factory** | `PaymentMethodProcessorFactory` chọn processor tương ứng với `WALLET` hoặc `CARD`. |
| **State** | Aggregate `Trip` kiểm soát các chuyển trạng thái hợp lệ trong vòng đời chuyến đi và thanh toán. |
| **Saga (orchestration)** | Trip Service lưu và điều phối Payment Saga/Refund Saga, gồm timeout, đối soát và hành động bù trừ. |
| **Transactional Outbox + Idempotent Consumer** | Bảo đảm sự kiện được phát sau khi dữ liệu nghiệp vụ commit; xử lý lại message không lặp tác dụng. |
| **Repository + Unit of Work** | Tách use case khỏi hạ tầng lưu trữ và gom thay đổi cần commit/rollback trong transaction. |
| **Polyglot Persistence** | Mỗi service chọn database phù hợp và sở hữu schema/dữ liệu của mình. |

Payment Service dùng sổ cái kép (Double-Entry) để ghi charge/refund; refund đảo các bút toán gốc thay vì tính lại theo tỷ lệ hiện tại. Hệ thống không dùng distributed transaction giữa các service.

## Công nghệ

| Phân lớp | Công nghệ |
|---|---|
| Backend | .NET 10, ASP.NET Core Web API |
| Gateway | YARP Reverse Proxy |
| Data access | EF Core 10, SQL Server, PostgreSQL/Npgsql, MongoDB.Driver |
| Messaging | RabbitMQ, MassTransit 8, Transactional Outbox |
| Authentication | JWT Bearer, BCrypt |
| Frontend | React 19, React Router, Vite |
| Test | xUnit, Moq, WebApplicationFactory |
| Build/Deploy | .NET CLI, npm, Docker Compose, Nginx/Caddy |

## Chạy nhanh trên Windows

Cần Docker Desktop, .NET 10 SDK, Node.js 22 và PowerShell. Mở PowerShell tại thư mục dự án:

```powershell
Copy-Item .env.example .env   # chỉ chạy lần đầu
.\1-check-tools.ps1
.\3-run-services.ps1
```

`3-run-services.ps1` khởi động hạ tầng Docker, sau đó mở các service .NET và frontend trong các cửa sổ terminal riêng. Giữ các cửa sổ đó mở khi sử dụng. Nếu đã có `.env`, bỏ qua `Copy-Item` để tránh ghi đè cấu hình. `.env.example` chỉ dành cho local/demo, không dùng nguyên giá trị mẫu trên production.

### Chạy từng thành phần

Khởi động database và RabbitMQ:

```powershell
docker compose up -d
docker compose ps
```

Chạy từng lệnh backend trong một terminal riêng:

```powershell
dotnet run --project src/IdentityService/IdentityService.Api
dotnet run --project src/TripService/TripService.Api
dotnet run --project src/MatchingService/MatchingService.Api
dotnet run --project src/PaymentService/PaymentService.Api
dotnet run --project src/ApiGateway
```

Chạy frontend trong terminal khác:

```powershell
cd frontend
npm ci
npm run dev
```

Identity, Trip và Payment áp dụng EF Core migrations khi khởi động. Matching tạo spatial index `2dsphere` và dữ liệu tài xế demo khi collection tương ứng chưa có dữ liệu.

## Tài khoản demo local

Các tài khoản seed dùng chung mật khẩu **`123456`**:

| Vai trò | Số điện thoại | Tên | Dữ liệu demo |
|---|---|---|---|
| Rider | `0900000001` | Nguyễn Văn An | Ví khởi tạo 500.000 đ |
| Rider | `0900000002` | Trần Thị Bình | Ví khởi tạo 20.000 đ |
| Driver | `0910000001` | Lê Văn Cường | Chợ Bến Thành |
| Driver | `0910000002` | Phạm Minh Dũng | Nhà thờ Đức Bà |
| Driver | `0910000003` | Hoàng Văn Em | Bitexco |
| Driver | `0910000004` | Võ Thị Phương | Dinh Độc Lập |
| Driver | `0910000005` | Đặng Quốc Gia | Đại học Sài Gòn |

Tài khoản Admin được cấu hình riêng bằng `Identity__AdminBootstrap__Phone` và `Identity__AdminBootstrap__Password`; không dùng mật khẩu demo trên môi trường thật. Tài khoản seed là dữ liệu kiểm thử dùng chung, không dùng dữ liệu cá nhân hoặc giao dịch thật.

## API, Swagger và health

| Thành phần | URL local |
|---|---|
| Trang chủ / tài liệu demo | <http://localhost:5173> |
| Swagger tổng hợp qua Gateway | <http://localhost:5000/swagger> |
| Gateway health tổng hợp | <http://localhost:5000/health> |
| Identity Swagger | <http://localhost:5004/swagger> |
| Trip Swagger | <http://localhost:5001/swagger> |
| Matching Swagger | <http://localhost:5002/swagger> |
| Payment Swagger | <http://localhost:5003/swagger> |
| Nhật ký hoạt động | <http://localhost:5173/log> |
| RabbitMQ Management UI | <http://localhost:15672> (`swiftride` / `swiftride`) |

Trong Swagger, gọi `POST /auth/login` bằng một tài khoản demo, sao chép JWT vào **Authorize**, rồi thử các API cần xác thực. Swagger được mở để phục vụ demo; các endpoint nghiệp vụ vẫn áp dụng authorization theo vai trò.

## Kiểm thử

```powershell
dotnet test SwiftRide.sln
cd frontend
npm ci
npm run lint
npm run build
```

CI trên GitHub Actions chạy backend build/test, health check và frontend build.

## Tài liệu dự án

- [Kiến trúc tổng thể và cơ sở dữ liệu](docs/KIEN-TRUC-TONG-THE-VA-CSDL.md)
- [Matching, định giá và truy vấn địa lý](docs/MATCHING-DINH-GIA-VA-GEO-QUERY.md)
- [Chiến lược tính giá](docs/PRICING-STRATEGIES.md)
- [Factory thanh toán và refund](docs/FACTORY-VA-REFUND-PAYMENT.md)
- [Payment/Refund Saga](docs/SAGA-VA-BOI-THUONG-THANH-TOAN.md)
- [Transactional Outbox và RabbitMQ](docs/RABBITMQ-TRONG-SWIFTRIDE.md)
- [Hợp đồng integration event](docs/INTEGRATION-EVENT-CONTRACT.md)
- [Tài khoản seed và kịch bản demo](docs/FRONTEND-VA-KICH-BAN-DEMO-E2E.md)
- [Hướng dẫn API và Postman](postman/TAI-LIEU-API-VA-POSTMAN.md)
- [Quy ước đóng góp](CONTRIBUTING.md)

## Cấu trúc repository

```text
src/
  ApiGateway/                 YARP Gateway
  BuildingBlocks/             Integration contracts, RabbitMQ, Outbox và logging
  IdentityService/            Identity API và các tầng Clean Architecture
  TripService/                Trip API, State và Saga orchestration
  MatchingService/             Matching API, pricing strategies và MongoDB
  PaymentService/              Payment API, Factory và ledger
frontend/                      React + Vite
tests/                         Unit/integration tests .NET
postman/                       API collections, environments và hướng dẫn
docs/                          Tài liệu kiến trúc, patterns và demo
docker-compose.yml             Hạ tầng local
docker-compose.prod.yml        Stack production
Dockerfile                     Build image cho các .NET service
```
