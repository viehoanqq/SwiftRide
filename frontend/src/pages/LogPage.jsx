import { useCallback, useState } from 'react';
import { Link } from 'react-router-dom';
import { logsApi } from '../api/logsApi';
import { getErrorMessage } from '../api/client';
import { useAuth } from '../auth/AuthContext';
import { homeOf } from '../auth/ProtectedRoute';
import usePolling from '../hooks/usePolling';

function formatTime(value) {
  if (!value) return '—';
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return '—';
  return date.toLocaleTimeString('vi-VN', { hour12: false });
}

export default function LogPage() {
  const { user } = useAuth();
  const [limit, setLimit] = useState(5);
  const [autoRefresh, setAutoRefresh] = useState(true);
  const [clearing, setClearing] = useState(false);
  const [actionError, setActionError] = useState('');

  const load = useCallback(signal => logsApi.getAll(limit, signal), [limit]);
  const { data, error, loading, refresh } = usePolling(load, autoRefresh);

  const handleClear = async () => {
    setActionError('');
    setClearing(true);
    try {
      await logsApi.clearAll();
      await refresh();
    } catch (err) {
      setActionError(getErrorMessage(err));
    } finally {
      setClearing(false);
    }
  };

  const services = data?.services ?? [];

  return (
    <main>
      <h1>Nhật ký hoạt động các Microservice (/log)</h1>
      <p>
        Hiển thị tối đa {limit} log gần nhất (mới nhất ở trên) cho từng service, đã lọc bớt polling GET lặp lại.
      </p>

      <form onSubmit={e => { e.preventDefault(); refresh(); }}>
        <fieldset>
          <legend>Điều khiển quan sát log</legend>
          <p>
            <label htmlFor="log-limit">Số dòng mỗi service: </label>
            <select
              id="log-limit"
              value={limit}
              onChange={e => setLimit(Number(e.target.value))}
            >
              <option value={4}>4 dòng gần nhất</option>
              <option value={5}>5 dòng gần nhất</option>
              <option value={10}>10 dòng gần nhất</option>
            </select>
            {' | '}
            <label>
              <input
                type="checkbox"
                checked={autoRefresh}
                onChange={e => setAutoRefresh(e.target.checked)}
              />{' '}
              Tự động cập nhật mỗi 3 giây
            </label>
          </p>
          <p>
            <button type="submit" disabled={loading}>Làm mới ngay</button>{' '}
            <button type="button" disabled={clearing} onClick={handleClear}>
              {clearing ? 'Đang xóa...' : 'Xóa log hiện tại'}
            </button>{' '}
            {user
              ? <Link to={homeOf(user.role)}>Quay về trang {user.role}</Link>
              : <Link to="/login">Trang đăng nhập</Link>}
          </p>
        </fieldset>
      </form>

      {data?.fetchedAtUtc && (
        <p>Cập nhật lúc: <strong>{formatTime(data.fetchedAtUtc)}</strong></p>
      )}
      {error && <p role="alert">Lỗi tải log: {error}</p>}
      {actionError && <p role="alert">{actionError}</p>}
      {loading && !data && <p>Đang tải nhật ký từ các service...</p>}

      {services.map(svc => (
        <section key={svc.service}>
          <h2>
            {svc.displayName || svc.service} — <code>{svc.status}</code>
          </h2>

          {svc.logs?.length > 0 ? (
            <table border="1" cellPadding="6" cellSpacing="0">
              <thead>
                <tr>
                  <th>Thời gian</th>
                  <th>Mức</th>
                  <th>Luồng</th>
                  <th>Nội dung</th>
                  <th>Mã theo dõi</th>
                </tr>
              </thead>
              <tbody>
                {svc.logs.map(entry => (
                  <tr key={`${svc.service}-${entry.id}`}>
                    <td><code>{formatTime(entry.timestampUtc)}</code></td>
                    <td><strong>{entry.level}</strong></td>
                    <td><code>{entry.source}</code></td>
                    <td>{entry.message}</td>
                    <td>
                      {entry.correlationId
                        ? <code title={entry.correlationId}>{entry.correlationId.slice(0, 8)}</code>
                        : '—'}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : (
            <p>
              {svc.status === 'Online'
                ? 'Chưa có log mới từ lúc khởi động hoặc sau khi xóa log.'
                : 'Không kết nối được service này.'}
            </p>
          )}
        </section>
      ))}
    </main>
  );
}
