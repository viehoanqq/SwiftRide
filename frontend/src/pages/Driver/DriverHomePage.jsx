import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { tripApi } from '../../api/tripApi';
import { availabilityApi } from '../../api/availabilityApi';
import { authApi } from '../../api/authApi';
import { getErrorMessage } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import usePolling from '../../hooks/usePolling';
import useDriverAvailability from '../../hooks/useDriverAvailability';
import { getRecentTrips, rememberTrip } from '../../utils/recentTrips';
import DriverAvailabilityForm from '../../components/Driver/DriverAvailabilityForm';
import DriverOffersList from '../../components/Driver/DriverOffersList';
import DriverTripLookup from '../../components/Driver/DriverTripLookup';

export default function DriverHomePage() {
  const { user, logout } = useAuth();
  const userId = user?.id;
  const navigate = useNavigate();
  const [me, setMe] = useState(null);
  const [busy, setBusy] = useState('');
  const locked = useRef(false);
  const [actionError, setActionError] = useState('');
  const [lookupTripId, setLookupTripId] = useState('');

  useEffect(() => {
    authApi.me().then(setMe).catch(() => {});
  }, []);

  const load = useCallback(async signal => {
    const [offers, current, availability] = await Promise.all([
      tripApi.getDriverOffers(signal),
      tripApi.getDriverCurrent(signal),
      availabilityApi.getMe(signal),
    ]);
    if (current && userId) rememberTrip(userId, current);
    return { offers, current, availability };
  }, [userId]);

  const { data, error, loading, refresh } = usePolling(load);
  const avail = useDriverAvailability(refresh, setActionError);
  const recentTrips = getRecentTrips(userId);
  const inProgress = ['DriverAccepted', 'EnRoute', 'PickedUp'].includes(data?.current?.status);
  const driverStatus = data?.availability?.status;
  const isDriverBusy = driverStatus === 'Busy' || inProgress;

  const respond = async (id, action) => {
    if (locked.current) return;
    locked.current = true;
    setBusy(id);
    setActionError('');
    avail.setAvailMessage('');
    try {
      await tripApi.driverAction(id, action);
      if (action === 'driver-accept') {
        navigate(`/driver/trips/${id}`);
        return;
      }
    } catch (err) {
      setActionError(getErrorMessage(err));
    } finally {
      await refresh();
      locked.current = false;
      setBusy('');
    }
  };

  const handleLookupSubmit = e => {
    e.preventDefault();
    const trimmed = lookupTripId.trim();
    if (trimmed) navigate(`/driver/trips/${trimmed}`);
  };

  return (
    <main>
      <h1>Driver — {user.name}</h1>
      <p>
        Mã tài xế: <code>{me?.id || user.id}</code>
        {me?.phone ? ` | SĐT: ${me.phone}` : ''}
      </p>
      <p>Lời mời và trạng thái trực tuyến tự cập nhật mỗi 3 giây.</p>
      <p>
        <Link to="/wallet">Ví của tôi</Link>{' | '}
        <button type="button" disabled={!!busy || avail.availSubmitting} onClick={refresh}>Tải lại</button>{' '}
        <button type="button" disabled={!!busy || avail.availSubmitting} onClick={logout}>Đăng xuất</button>
      </p>

      {loading && <p>Đang tải...</p>}
      {error && <p role="alert">{error}</p>}
      {actionError && <p role="alert">{actionError}</p>}
      {avail.availMessage && <p>{avail.availMessage}</p>}

      <DriverAvailabilityForm
        availability={data?.availability}
        loading={loading}
        driverStatus={driverStatus}
        isDriverBusy={isDriverBusy}
        availSubmitting={avail.availSubmitting}
        placeId={avail.placeId}
        setPlaceId={avail.setPlaceId}
        customLat={avail.customLat}
        setCustomLat={avail.setCustomLat}
        customLng={avail.customLng}
        setCustomLng={avail.setCustomLng}
        onSetOnline={avail.handleSetOnline}
        onSetOffline={avail.handleSetOffline}
      />

      <section>
        <h2>Chuyến hiện tại</h2>
        {data?.current ? (
          <p>
            Mã chuyến: <code>{data.current.id}</code> — Trạng thái: <strong>{data.current.status}</strong>{' '}
            <Link to={`/driver/trips/${data.current.id}`}>Mở chuyến</Link>
          </p>
        ) : (
          !loading && !error && <p>Chưa có chuyến đang thực hiện.</p>
        )}
      </section>

      <DriverOffersList offers={data?.offers} busy={busy} inProgress={inProgress} error={error} onRespond={respond} />
      <DriverTripLookup
        lookupTripId={lookupTripId}
        setLookupTripId={setLookupTripId}
        recentTrips={recentTrips}
        onSubmit={handleLookupSubmit}
      />
    </main>
  );
}
