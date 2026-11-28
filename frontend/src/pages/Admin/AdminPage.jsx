import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { authApi } from '../../api/authApi';
import { healthApi } from '../../api/healthApi';
import { tripApi } from '../../api/tripApi';
import { getErrorMessage } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import usePolling from '../../hooks/usePolling';
import RefundApprovalSection, { REASON_OPTIONS } from '../../components/Admin/RefundApprovalSection';
import SystemHealthSection from '../../components/Admin/SystemHealthSection';

export default function AdminPage() {
  const { user, logout } = useAuth();
  const [me, setMe] = useState(null);
  const fetchHealth = useCallback(signal => healthApi.check(signal), []);
  const { data: health, loading: healthLoading, error: healthError, refresh: loadHealth } =
    usePolling(fetchHealth, false);

  const [tripId, setTripId] = useState('');
  const [reasonCode, setReasonCode] = useState(REASON_OPTIONS[0].value);
  const [evidenceReference, setEvidenceReference] = useState('case-001');
  const [submitting, setSubmitting] = useState(false);
  const [refundResult, setRefundResult] = useState(null);
  const [refundError, setRefundError] = useState('');

  useEffect(() => {
    authApi.me().then(setMe).catch(() => {});
  }, []);

  const handleApproveRefund = async e => {
    e.preventDefault();
    setRefundError('');
    setRefundResult(null);

    const trimmedTripId = tripId.trim();
    const trimmedEvidence = evidenceReference.trim();
    if (!trimmedTripId) {
      setRefundError('Vui lòng nhập Mã chuyến đi (Trip ID).');
      return;
    }
    if (!trimmedEvidence || trimmedEvidence.length > 200) {
      setRefundError('Mã hồ sơ / bằng chứng bắt buộc và tối đa 200 ký tự.');
      return;
    }

    setSubmitting(true);
    try {
      const res = await tripApi.approveRefund(trimmedTripId, reasonCode, trimmedEvidence);
      setRefundResult({
        tripId: trimmedTripId,
        status: res.status,
        reasonCode,
        evidenceReference: trimmedEvidence,
        at: new Date().toLocaleString('vi-VN'),
      });
    } catch (err) {
      setRefundError(getErrorMessage(err));
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <main>
      <h1>Quản trị viên (Admin) — {user?.name}</h1>
      <p>
        Mã tài khoản: <code>{me?.id || user?.id}</code>
        {me?.phone ? ` | SĐT: ${me.phone}` : ''}
        {' | '}Vai trò: <strong>{me?.role || user?.role}</strong>
      </p>
      <p>
        <button type="button" disabled={healthLoading} onClick={loadHealth}>
          {healthLoading ? 'Đang kiểm tra...' : 'Kiểm tra sức khỏe hệ thống (/health)'}
        </button>{' '}
        <Link to="/log">Xem log các service (/log)</Link>{' | '}
        <button type="button" onClick={logout}>Đăng xuất</button>
      </p>

      <RefundApprovalSection
        tripId={tripId}
        setTripId={setTripId}
        reasonCode={reasonCode}
        setReasonCode={setReasonCode}
        evidenceReference={evidenceReference}
        setEvidenceReference={setEvidenceReference}
        submitting={submitting}
        refundError={refundError}
        refundResult={refundResult}
        onSubmit={handleApproveRefund}
      />

      <SystemHealthSection health={health} healthError={healthError} />
    </main>
  );
}
