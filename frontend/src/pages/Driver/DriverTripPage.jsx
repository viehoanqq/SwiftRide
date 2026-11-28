import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { tripApi } from '../../api/tripApi';
import useTripPayment from '../../hooks/useTripPayment';
import { getErrorMessage } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import usePolling from '../../hooks/usePolling';
import TripDetails from '../../components/TripDetails';
import DriverTripPaymentPanel from '../../components/Driver/DriverTripPaymentPanel';
import { rememberTrip } from '../../utils/recentTrips';

const PROGRESS_ACTIONS = {
  DriverAccepted: ['en-route', 'Bắt đầu đến đón (EnRoute)'],
  EnRoute: ['pickup', 'Đã đón khách (PickedUp)'],
  PickedUp: ['dropoff', 'Đã trả khách & Thanh toán (DroppedOff)'],
};

export default function DriverTripPage() {
  const { id } = useParams();
  const navigate = useNavigate();
  const { user } = useAuth();
  const load = useCallback(signal => tripApi.getById(id, signal), [id]);
  const { data: trip, loading, error, refresh } = usePolling(load);
  const [submitting, setSubmitting] = useState(false);
  const locked = useRef(false);
  const [actionError, setActionError] = useState('');

  const { data: payment, error: paymentError, refresh: refreshPayment } = useTripPayment(id, trip?.status);

  useEffect(() => {
    if (trip && user?.id) {
      rememberTrip(user.id, trip);
    }
  }, [trip, user?.id]);

  const progressAction = trip?.driver?.id === user.id ? PROGRESS_ACTIONS[trip.status] : null;

  const runDriverAction = async actionName => {
    if (locked.current) return;
    locked.current = true;
    setSubmitting(true);
    setActionError('');
    try {
      await tripApi.driverAction(id, actionName);
      if (actionName === 'driver-reject') {
        navigate('/driver');
        return;
      }
    } catch (err) {
      setActionError(getErrorMessage(err));
    } finally {
      await refresh();
      await refreshPayment();
      locked.current = false;
      setSubmitting(false);
    }
  };

  return (
    <main>
      <h1>Chuyến của tài xế</h1>
      <p>Mã chuyến: <code>{id}</code></p>
      {loading && <p>Đang tải...</p>}
      {error && <p role="alert">{error}</p>}
      {actionError && <p role="alert">{actionError}</p>}

      {trip && (
        <>
          <DriverTripPaymentPanel trip={trip} payment={payment} paymentError={paymentError} />
          <TripDetails trip={trip} />

          {trip.status === 'DriverOffered' && (
            <fieldset disabled={submitting || !!error}>
              <legend>Phản hồi lời mời chuyến</legend>
              <button type="button" onClick={() => runDriverAction('driver-accept')}>
                {submitting ? 'Đang xử lý...' : 'Nhận chuyến'}
              </button>{' '}
              <button type="button" onClick={() => runDriverAction('driver-reject')}>
                Từ chối chuyến
              </button>
            </fieldset>
          )}

          {progressAction && (
            <p>
              <button
                type="button"
                disabled={submitting || !!error}
                onClick={() => runDriverAction(progressAction[0])}
              >
                {submitting ? 'Đang xử lý...' : progressAction[1]}
              </button>
            </p>
          )}
        </>
      )}

      <p>
        <button type="button" disabled={submitting} onClick={() => { refresh(); refreshPayment(); }}>
          Tải lại
        </button>
      </p>
      <p>
        <Link to="/wallet">Ví của tôi</Link>
        {' | '}
        <Link to="/driver">Về trang Driver</Link>
      </p>
    </main>
  );
}
