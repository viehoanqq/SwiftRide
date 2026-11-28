export default function SystemHealthSection({ health, healthError }) {
  return (
    <section>
      <h2>2. Trạng thái hệ thống qua API Gateway (/health)</h2>
      {healthError && <p role="alert">{healthError}</p>}
      {health && (
        <>
          <p>Trạng thái tổng thể: <strong>{health.status}</strong></p>
          {health.services?.length > 0 && (
            <table border="1" cellPadding="8" cellSpacing="0">
              <thead>
                <tr>
                  <th>Microservice</th>
                  <th>Cơ sở dữ liệu</th>
                  <th>Trạng thái</th>
                </tr>
              </thead>
              <tbody>
                {health.services.map(svc => (
                  <tr key={svc.service}>
                    <td><code>{svc.service}</code></td>
                    <td>{svc.database || '—'}</td>
                    <td><strong>{svc.status}</strong></td>
                  </tr>
                ))}
              </tbody>
            </table>
          )}
        </>
      )}
    </section>
  );
}
