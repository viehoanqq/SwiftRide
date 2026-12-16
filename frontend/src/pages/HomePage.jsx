import { useCallback } from 'react';
import { healthApi } from '../api/healthApi';
import { logsApi } from '../api/logsApi';
import usePolling from '../hooks/usePolling';
import './HomePage.css';

function formatTime(value) {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '—';
  return date.toLocaleString('vi-VN', { hour12: false });
}

export default function HomePage() {
  const loadHealth = useCallback(signal => healthApi.check(signal), []);
  const {
    data: health,
    error: healthError,
    loading: healthLoading,
    refresh: refreshHealth,
  } = usePolling(loadHealth, false);

  const loadLogs = useCallback(signal => logsApi.getAll(3, signal), []);
  const {
    data: logs,
    error: logsError,
    loading: logsLoading,
    refresh: refreshLogs,
  } = usePolling(loadLogs, false);

  return (
    <main className="home-page">
      <header className="home-header">
        <h1>SwiftRide - Hệ thống đặt xe công nghệ</h1>
        <p>
          Đồ án Kiến trúc Phần mềm, Khoa Công nghệ Thông tin,
          Trường Đại học Sài Gòn. Hệ thống minh họa kiến trúc microservices,
          event-driven, transactional outbox và payment/refund saga.
        </p>
        <nav className="home-nav" aria-label="Điều hướng">
          <a href="/swagger/">Swagger</a>
          <a href="/login">Đăng nhập</a>
          <a href="/register">Đăng ký Rider/Driver</a>
        </nav>
      </header>

      <div className="home-grid">
      <fieldset className="home-card home-card--swagger">
        <legend>Swagger và API</legend>
        <p>
          <a href="/swagger/">Mở Swagger UI tổng hợp</a> (chọn service trong danh sách).
          Các API yêu cầu xác thực cần JWT.
        </p>
        <ul>
          <li>Identity: <a href="/_docs/identity/swagger/v1/swagger.json">OpenAPI JSON</a></li>
          <li>Trip: <a href="/_docs/trip/swagger/v1/swagger.json">OpenAPI JSON</a></li>
          <li>Matching: <a href="/_docs/matching/swagger/v1/swagger.json">OpenAPI JSON</a></li>
          <li>Payment: <a href="/_docs/payment/swagger/v1/swagger.json">OpenAPI JSON</a></li>
        </ul>
      </fieldset>

      <fieldset className="home-card home-card--health">
        <legend>API health</legend>
        <p>
          <button type="button" onClick={refreshHealth} disabled={healthLoading}>
            {healthLoading ? 'Đang tải...' : 'Làm mới trạng thái'}
          </button>{' '}
          <a href="/health">Mở endpoint /health</a>
        </p>
        {healthError && <p role="alert">Lỗi tải health: {healthError}</p>}
        {health && (
          <>
            <p>Trạng thái tổng thể: <strong>{health.status}</strong></p>
            <table className="home-table">
              <thead>
                <tr><th>Service</th><th>Database</th><th>Trạng thái</th></tr>
              </thead>
              <tbody>
                {(health.services ?? []).map(service => (
                  <tr key={service.service}>
                    <td>{service.service}</td>
                    <td>{service.database ?? '—'}</td>
                    <td>{service.status}</td>
                  </tr>
                ))}
              </tbody>
            </table>
            <details className="home-json">
              <summary>JSON response</summary>
              <pre>{JSON.stringify(health, null, 2)}</pre>
            </details>
          </>
        )}
        {healthLoading && !health && <p>Đang kiểm tra các service...</p>}
      </fieldset>

      <fieldset className="home-card home-card--logs">
        <legend>Nhật ký hoạt động</legend>
        <p>
          <button type="button" onClick={refreshLogs} disabled={logsLoading}>
            {logsLoading ? 'Đang tải...' : 'Làm mới log'}
          </button>{' '}
          <a href="/log">Mở trang log đầy đủ</a>
        </p>
        {logsError && <p role="alert">Lỗi tải log: {logsError}</p>}
        {logs?.fetchedAtUtc && <p>Cập nhật lúc: {formatTime(logs.fetchedAtUtc)}</p>}
        {logsLoading && !logs && <p>Đang tải log từ các service...</p>}
        {(logs?.services ?? []).map(service => (
          <section className="home-log-service" key={service.service}>
            <h3>{service.displayName || service.service} — {service.status}</h3>
            {service.logs?.length ? (
              <table className="home-table">
                <thead>
                  <tr><th>Thời gian</th><th>Mức</th><th>Nội dung</th></tr>
                </thead>
                <tbody>
                  {service.logs.slice(0, 3).map(entry => (
                    <tr key={`${service.service}-${entry.id}`}>
                      <td>{formatTime(entry.timestampUtc)}</td>
                      <td>{entry.level}</td>
                      <td>{entry.message}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            ) : (
              <p>{service.status === 'Online' ? 'Chưa có log.' : 'Không kết nối được service này.'}</p>
            )}
          </section>
        ))}
      </fieldset>

      <fieldset className="home-card home-card--accounts">
        <legend>Tài khoản demo</legend>
        <p>Mật khẩu chung cho tài khoản seed: <code>123456</code>.</p>
        <div className="home-table-wrap">
        <table className="home-table">
          <thead>
            <tr>
              <th>Vai trò</th>
              <th>Số điện thoại</th>
              <th>Tên</th>
              <th>Thông tin demo</th>
            </tr>
          </thead>
          <tbody>
            <tr><td>Rider</td><td>0900000001</td><td>Nguyễn Văn An</td><td>Ví seed 500.000 đ</td></tr>
            <tr><td>Rider</td><td>0900000002</td><td>Trần Thị Bình</td><td>Ví seed 20.000 đ</td></tr>
            <tr><td>Driver</td><td>0910000001</td><td>Lê Văn Cường</td><td>Chợ Bến Thành</td></tr>
            <tr><td>Driver</td><td>0910000002</td><td>Phạm Minh Dũng</td><td>Nhà thờ Đức Bà</td></tr>
            <tr><td>Driver</td><td>0910000003</td><td>Hoàng Văn Em</td><td>Bitexco</td></tr>
            <tr><td>Driver</td><td>0910000004</td><td>Võ Thị Phương</td><td>Dinh Độc Lập</td></tr>
            <tr><td>Driver</td><td>0910000005</td><td>Đặng Quốc Gia</td><td>Đại học Sài Gòn</td></tr>
          </tbody>
        </table>
        </div>
        <p>
          Đây là tài khoản công khai dùng chung; dữ liệu demo có thể bị thay đổi khi kiểm thử.
          Không dùng cho dữ liệu cá nhân hoặc giao dịch thật. Tài khoản Admin không được công khai,
          được cấu hình riêng khi triển khai.
        </p>
      </fieldset>

      <fieldset className="home-card home-card--testing">
        <legend>Cách kiểm thử API</legend>
        <ol>
          <li>Mở <a href="/swagger/">Swagger UI</a> và chọn service.</li>
          <li>Gọi <code>POST /auth/login</code> bằng số điện thoại và mật khẩu demo.</li>
          <li>Sao chép JWT vào nút Authorize để gọi API cần đăng nhập.</li>
        </ol>
      </fieldset>

      <fieldset className="home-card home-card--architecture">
        <legend>Kiến trúc</legend>
        <ul>
          <li>API Gateway định tuyến request và tổng hợp Swagger.</li>
          <li>Identity quản lý tài khoản và JWT; Trip quản lý chuyến đi.</li>
          <li>Matching ghép tài xế; Payment xử lý ví, thanh toán và hoàn tiền.</li>
          <li>RabbitMQ truyền sự kiện; dữ liệu lưu trên SQL Server, MongoDB và PostgreSQL.</li>
        </ul>
      </fieldset>

      </div>
    </main>
  );
}
