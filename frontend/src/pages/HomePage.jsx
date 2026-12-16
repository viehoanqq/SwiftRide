export default function HomePage() {
  return (
    <div className="landing">
      <style>{`
        .landing {
          margin: -8px;
          min-height: 100vh;
          background: #f4f7fb;
          color: #172033;
          font-family: Inter, ui-sans-serif, system-ui, -apple-system, BlinkMacSystemFont, "Segoe UI", sans-serif;
          line-height: 1.6;
        }
        .landing * { box-sizing: border-box; }
        .landing a { color: #155eef; }
        .landing .wrap { width: min(1120px, calc(100% - 40px)); margin: 0 auto; }
        .landing .nav {
          display: flex; align-items: center; justify-content: space-between;
          gap: 20px; padding: 18px 0;
        }
        .landing .brand { color: #fff; font-size: 1.1rem; font-weight: 800; text-decoration: none; }
        .landing .nav-links { display: flex; flex-wrap: wrap; gap: 18px; }
        .landing .nav-links a { color: #d7e3ff; font-size: .92rem; text-decoration: none; }
        .landing .hero {
          color: #fff;
          background: radial-gradient(ellipse at 75% 15%, #254e91 0, transparent 38%), #101b32;
          padding: 0 0 64px;
        }
        .landing .hero-content { max-width: 760px; padding-top: 52px; }
        .landing .eyebrow {
          color: #a9c5ff; font-size: .8rem; font-weight: 800;
          letter-spacing: .13em; text-transform: uppercase;
        }
        .landing h1 { margin: 10px 0 14px; font-size: clamp(2.4rem, 6vw, 4.5rem); line-height: 1.05; }
        .landing .hero p { max-width: 700px; color: #d5deef; font-size: 1.1rem; }
        .landing .actions { display: flex; flex-wrap: wrap; gap: 12px; margin-top: 26px; }
        .landing .button {
          display: inline-flex; align-items: center; justify-content: center;
          min-height: 44px; padding: 10px 17px; border: 1px solid #ffffff40;
          border-radius: 9px; color: #fff; font-weight: 700; text-decoration: none;
        }
        .landing .button.primary { border-color: #467bff; background: #467bff; }
        .landing main { padding: 34px 0 56px; }
        .landing section { margin: 0 0 42px; }
        .landing h2 { margin: 0 0 8px; font-size: 1.65rem; line-height: 1.25; }
        .landing .lead { margin: 0 0 20px; color: #58657a; }
        .landing .grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(230px, 1fr)); gap: 14px; }
        .landing .card {
          padding: 20px; border: 1px solid #e0e6ef; border-radius: 12px;
          background: #fff; box-shadow: 0 5px 18px #17203308;
        }
        .landing .card h3 { margin: 0 0 7px; font-size: 1.05rem; }
        .landing .card p { margin: 0 0 12px; color: #58657a; }
        .landing .card a { font-weight: 700; }
        .landing .table-wrap { overflow-x: auto; border: 1px solid #e0e6ef; border-radius: 12px; background: #fff; }
        .landing table { width: 100%; border-collapse: collapse; min-width: 700px; }
        .landing th, .landing td { padding: 12px 15px; border-bottom: 1px solid #e9edf3; text-align: left; }
        .landing th { background: #f8faff; color: #46536a; font-size: .86rem; }
        .landing tr:last-child td { border-bottom: 0; }
        .landing code, .landing .credential {
          padding: 2px 6px; border-radius: 5px; background: #edf2fa;
          color: #243b67; font-family: ui-monospace, SFMono-Regular, Menlo, monospace;
        }
        .landing .notice {
          margin-top: 14px; padding: 14px 16px; border-left: 4px solid #e4a11b;
          border-radius: 7px; background: #fff8e8; color: #674b12;
        }
        .landing .steps { display: grid; grid-template-columns: repeat(auto-fit, minmax(210px, 1fr)); gap: 14px; }
        .landing .step { padding: 17px; border-radius: 10px; background: #eaf0fb; }
        .landing .step strong { display: block; margin-bottom: 5px; }
        .landing footer { padding: 22px 0; border-top: 1px solid #e0e6ef; color: #667085; font-size: .9rem; }
        @media (max-width: 600px) {
          .landing .nav { align-items: flex-start; flex-direction: column; }
          .landing .hero-content { padding-top: 35px; }
          .landing .hero { padding-bottom: 44px; }
        }
      `}</style>

      <header className="hero">
        <div className="wrap">
          <nav className="nav" aria-label="Điều hướng chính">
            <a className="brand" href="/">SwiftRide</a>
            <div className="nav-links">
              <a href="#apis">API</a>
              <a href="#demo">Tài khoản demo</a>
              <a href="#architecture">Kiến trúc</a>
              <a href="/login">Đăng nhập</a>
            </div>
          </nav>
          <div className="hero-content">
            <div className="eyebrow">Đồ án Kiến trúc Phần mềm · Đại học Sài Gòn</div>
            <h1>Nền tảng đặt xe SwiftRide</h1>
            <p>
              Hệ thống đặt xe công nghệ minh họa kiến trúc microservices, giao tiếp
              hướng sự kiện, transactional outbox và quy trình thanh toán/hoàn tiền saga.
              Đây là trang thông tin và kiểm thử API; các chức năng nghiệp vụ được thử qua Swagger.
            </p>
            <div className="actions">
              <a className="button primary" href="/swagger/">Mở Swagger UI</a>
              <a className="button" href="/health">Kiểm tra sức khỏe hệ thống</a>
              <a className="button" href="/login">Mở trang đăng nhập</a>
            </div>
          </div>
        </div>
      </header>

      <main className="wrap">
        <section id="apis">
          <h2>API dành cho kiểm thử</h2>
          <p className="lead">
            Swagger UI tổng hợp các API của bốn service. Mở giao diện rồi chọn service
            ở danh sách tài liệu phía trên; các API yêu cầu đăng nhập cần JWT.
          </p>
          <div className="grid">
            {[
              ['Identity Service', 'Đăng ký, đăng nhập và thông tin tài khoản.', '/_docs/identity/swagger/v1/swagger.json'],
              ['Trip Service', 'Báo giá, đặt xe, vòng đời chuyến đi và hoàn tiền.', '/_docs/trip/swagger/v1/swagger.json'],
              ['Matching Service', 'Trạng thái tài xế và ghép chuyến.', '/_docs/matching/swagger/v1/swagger.json'],
              ['Payment Service', 'Ví, thanh toán và giao dịch.', '/_docs/payment/swagger/v1/swagger.json'],
            ].map(([name, description, spec]) => (
              <article className="card" key={name}>
                <h3>{name}</h3>
                <p>{description}</p>
                <a href="/swagger/">Mở trong Swagger UI</a>
                <span> · </span>
                <a href={spec} target="_blank" rel="noreferrer">OpenAPI JSON</a>
              </article>
            ))}
          </div>
        </section>

        <section id="demo">
          <h2>Tài khoản demo</h2>
          <p className="lead">
            Mật khẩu chung của các tài khoản seed: <span className="credential">123456</span>.
            Dùng các tài khoản này để đăng nhập hoặc lấy JWT tại Identity Service.
          </p>
          <div className="table-wrap">
            <table>
              <thead>
                <tr><th>Vai trò</th><th>Tài khoản</th><th>Tên</th><th>Dữ liệu demo</th></tr>
              </thead>
              <tbody>
                <tr><td>Rider</td><td><code>0900000001</code></td><td>Nguyễn Văn An</td><td>Ví seed 500.000 đ</td></tr>
                <tr><td>Rider</td><td><code>0900000002</code></td><td>Trần Thị Bình</td><td>Ví seed 20.000 đ</td></tr>
                <tr><td>Driver</td><td><code>0910000001</code></td><td>Lê Văn Cường</td><td>Chợ Bến Thành</td></tr>
                <tr><td>Driver</td><td><code>0910000002</code></td><td>Phạm Minh Dũng</td><td>Nhà thờ Đức Bà</td></tr>
                <tr><td>Driver</td><td><code>0910000003</code></td><td>Hoàng Văn Em</td><td>Bitexco</td></tr>
                <tr><td>Driver</td><td><code>0910000004</code></td><td>Võ Thị Phương</td><td>Dinh Độc Lập</td></tr>
                <tr><td>Driver</td><td><code>0910000005</code></td><td>Đặng Quốc Gia</td><td>Đại học Sài Gòn</td></tr>
              </tbody>
            </table>
          </div>
          <div className="notice">
            Đây là tài khoản demo công khai, dữ liệu có thể được người khác thay đổi khi kiểm thử.
            Không dùng cho dữ liệu cá nhân hoặc giao dịch thật. Tài khoản Admin không được công khai;
            Admin được cấp riêng qua cấu hình triển khai.
          </div>
        </section>

        <section>
          <h2>Bắt đầu kiểm thử</h2>
          <div className="steps">
            <div className="step"><strong>1. Mở Swagger UI</strong>Chọn service cần kiểm thử tại <a href="/swagger/">/swagger</a>.</div>
            <div className="step"><strong>2. Lấy JWT</strong>Gọi <code>POST /auth/login</code> bằng số điện thoại và mật khẩu demo.</div>
            <div className="step"><strong>3. Authorize</strong>Sao chép token vào nút Authorize trong Swagger để gọi các API có bảo vệ.</div>
            <div className="step"><strong>4. Kiểm tra trạng thái</strong>Xem sức khỏe tổng hợp tại <a href="/health">/health</a> hoặc <a href="/log">log dịch vụ</a>.</div>
          </div>
        </section>

        <section id="architecture">
          <h2>Kiến trúc tổng quan</h2>
          <p className="lead">
            Mọi request bên ngoài đi qua API Gateway. Các service được triển khai riêng
            và trao đổi sự kiện qua RabbitMQ; dữ liệu dùng cơ sở dữ liệu phù hợp theo từng service.
          </p>
          <div className="grid">
            <article className="card"><h3>API Gateway</h3><p>Cổng vào duy nhất, định tuyến API và tổng hợp Swagger.</p></article>
            <article className="card"><h3>Identity & Trip</h3><p>Quản lý xác thực/JWT, hành khách, tài xế và vòng đời chuyến đi.</p></article>
            <article className="card"><h3>Matching & Payment</h3><p>Ghép tài xế, quản lý ví, thanh toán và quy trình hoàn tiền.</p></article>
            <article className="card"><h3>Hạ tầng dữ liệu</h3><p>SQL Server, MongoDB, PostgreSQL và RabbitMQ chạy trong Docker.</p></article>
          </div>
        </section>

        <footer>
          SwiftRide · .NET 10 · Microservices · Event-driven · Polyglot Persistence
        </footer>
      </main>
    </div>
  );
}
