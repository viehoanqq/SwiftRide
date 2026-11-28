import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { tripApi } from '../../api/tripApi';
import { paymentApi } from '../../api/paymentApi';
import useTripPayment from '../../hooks/useTripPayment';
import { getErrorMessage } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import usePolling from '../../hooks/usePolling';
import TripDetails from '../../components/TripDetails';
import TripPaymentStatusPanel from '../../components/Rider/TripPaymentStatusPanel';
import TripConfirmForm, { CARD_TOKEN_OPTIONS } from '../../components/Rider/TripConfirmForm';
import { rememberTrip } from '../../utils/recentTrips';

const PAYMENT_METHOD_LABEL = {
  WALLET: 'Ví (WALLET)',
  CARD: 'Thẻ giả lập (CARD)',
};

export default function TripPage() {
  const { id } = useParams();
  const { user } = useAuth();
  const load = useCallback(signal => tripApi.getById(id, signal), [id]);
  const { data: trip, error, loading, refresh } = usePolling(load);

  const [paymentMethod, setPaymentMethod] = useState('WALLET');
  const [cardTokenOption, setCardTokenOption] = useState(CARD_TOKEN_OPTIONS[0].value);
  const [customCardToken, setCustomCardToken] = useState('');
  const [actionError, setActionError] = useState('');
  const [submitting, setSubmitting] = useState(false);

  const { data: paymentInfo, loading: paymentLoading, error: paymentError, refresh: refreshPayment } =
    useTripPayment(id, trip?.status);

  const [directPayment, setDirectPayment] = useState(null);
  const [directPaymentError, setDirectPaymentError] = useState('');
  const [directPaymentLoading, setDirectPaymentLoading] = useState(false);

  const locked = useRef(false);

  useEffect(() => {
    if (trip && user?.id) rememberTrip(user.id, trip);
  }, [trip, user?.id]);

  const confirm = async accept => {
    if (locked.current) return;
    setActionError('');

    let resolvedCardToken = null;
    if (accept && paymentMethod === 'CARD') {
      resolvedCardToken = cardTokenOption === 'custom' ? customCardToken.trim() : cardTokenOption;
      if (!resolvedCardToken) {
        setActionError('Vui lòng chọn hoặc nhập CardToken khi thanh toán bằng Thẻ (CARD).');
        return;
      }
    }

    locked.current = true;
    setSubmitting(true);
    try {
      if (accept) await tripApi.confirm(id, true, paymentMethod, resolvedCardToken);
      else await tripApi.cancel(id);
    } catch (err) {
      setActionError(getErrorMessage(err));
    } finally {
      await refresh();
      locked.current = false;
      setSubmitting(false);
    }
  };

  const handleLoadPaymentById = async paymentId => {
    if (!paymentId) return;
    setDirectPaymentLoading(true);
    setDirectPaymentError('');
    try {
      setDirectPayment(await paymentApi.getById(paymentId));
    } catch (err) {
      setDirectPaymentError(getErrorMessage(err));
    } finally {
      setDirectPaymentLoading(false);
    }
  };

  const paidAmount = paymentInfo?.amount ?? trip?.fare?.price;
  const rawMethod = paymentInfo?.method ?? paymentInfo?.paymentMethod ?? trip?.fare?.paymentMethod;
  const methodDisplay = PAYMENT_METHOD_LABEL[rawMethod] || rawMethod || 'Không xác định';

  return (
    <main>
      <h1>Chi tiết chuyến</h1>
      <p>Mã chuyến: <code>{id}</code></p>
      <p>Thông tin tài xế, thanh toán và lịch sử tự cập nhật mỗi 3 giây.</p>
      {loading && <p>Đang tải chuyến...</p>}
      {error && <p role="alert">{error}</p>}
      {actionError && <p role="alert">{actionError}</p>}

      {trip && (
        <>
          <TripPaymentStatusPanel
            trip={trip} paymentInfo={paymentInfo} paymentLoading={paymentLoading} paymentError={paymentError}
            paidAmount={paidAmount} methodDisplay={methodDisplay} directPaymentLoading={directPaymentLoading}
            directPaymentError={directPaymentError} directPayment={directPayment} onLoadPaymentById={handleLoadPaymentById}
          />
          <TripDetails trip={trip} />

          {['Requested', 'FindingDriver'].includes(trip.status) && (
            <div>
              <p role="status">{trip.status === 'Requested'
                ? 'Đang tính giá chuyến đi. Báo giá sẽ tự hiển thị khi có kết quả.'
                : 'Đang tìm tài xế phù hợp. Trạng thái sẽ tự cập nhật khi có kết quả.'}</p>
              <button disabled={submitting || !!error} onClick={() => confirm(false)}>Hủy yêu cầu</button>
            </div>
          )}

          {trip.status === 'Quoted' && trip.fare?.status === 'Pending' && (
            <TripConfirmForm
              submitting={submitting} error={error} paymentMethod={paymentMethod} setPaymentMethod={setPaymentMethod}
              cardTokenOption={cardTokenOption} setCardTokenOption={setCardTokenOption}
              customCardToken={customCardToken} setCustomCardToken={setCustomCardToken} onConfirm={confirm}
            />
          )}

          {trip.status === 'DriverOffered' && <p>Đang chờ tài xế phản hồi lời mời nhận chuyến...</p>}
          {trip.status === 'Cancelled' && <p>Bạn đã từ chối báo giá và hủy chuyến đi này.</p>}
          {trip.status === 'Failed' && <p>Không tìm được tài xế phù hợp cho chuyến này.</p>}
        </>
      )}

      <p>
        <button type="button" disabled={submitting} onClick={() => { refresh(); refreshPayment(); }}>Tải lại</button>
      </p>
      <p>
        <Link to="/rider/book">Đặt chuyến mới</Link>{' | '}
        <Link to="/wallet">Ví của tôi</Link>{' | '}
        <Link to="/rider" state={{ showHome: true }}>Về trang Rider</Link>
      </p>
    </main>
  );
}
