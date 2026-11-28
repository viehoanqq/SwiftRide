import { useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { tripApi } from '../../api/tripApi';
import { getErrorMessage } from '../../api/client';
import { useAuth } from '../../auth/AuthContext';
import { places } from '../../data/places';
import { rememberTrip } from '../../utils/recentTrips';
import LocationPickerFieldset from '../../components/Rider/LocationPickerFieldset';

export default function BookPage() {
  const navigate = useNavigate();
  const { user } = useAuth();

  const [pickupId, setPickupId] = useState(places[0].id);
  const [customPickup, setCustomPickup] = useState({
    address: '',
    lat: String(places[0].lat),
    lng: String(places[0].lng),
  });

  const [dropoffId, setDropoffId] = useState(places[1].id);
  const [customDropoff, setCustomDropoff] = useState({
    address: '',
    lat: String(places[1].lat),
    lng: String(places[1].lng),
  });

  const [error, setError] = useState('');
  const [loading, setLoading] = useState(false);

  const resolveLocation = (selectedId, custom) => {
    if (selectedId === 'custom') {
      return { address: custom.address.trim(), lat: Number(custom.lat), lng: Number(custom.lng) };
    }
    const found = places.find(place => place.id === selectedId);
    return { address: found.address, lat: found.lat, lng: found.lng };
  };

  const handleSubmit = async event => {
    event.preventDefault();
    setError('');

    const pickup = resolveLocation(pickupId, customPickup);
    const dropoff = resolveLocation(dropoffId, customDropoff);

    if (!pickup.address || !dropoff.address) {
      setError('Vui lòng nhập đầy đủ địa chỉ điểm đón và điểm đến.');
      return;
    }

    if (
      !Number.isFinite(pickup.lat) || !Number.isFinite(pickup.lng) ||
      pickup.lat < -90 || pickup.lat > 90 || pickup.lng < -180 || pickup.lng > 180 ||
      !Number.isFinite(dropoff.lat) || !Number.isFinite(dropoff.lng) ||
      dropoff.lat < -90 || dropoff.lat > 90 || dropoff.lng < -180 || dropoff.lng > 180
    ) {
      setError('Tọa độ không hợp lệ (-90 <= lat <= 90, -180 <= lng <= 180).');
      return;
    }

    if (pickup.lat === dropoff.lat && pickup.lng === dropoff.lng) {
      setError('Điểm đón và điểm đến phải có tọa độ khác nhau.');
      return;
    }

    setLoading(true);
    try {
      const trip = await tripApi.create({ pickup, dropoff });
      if (user?.id && trip?.tripId) {
        rememberTrip(user.id, { id: trip.tripId, status: trip.status, pickup, dropoff });
      }
      navigate(`/rider/trips/${trip.tripId}`);
    } catch (requestError) {
      setError(getErrorMessage(requestError));
    } finally {
      setLoading(false);
    }
  };

  return (
    <main>
      <h1>Đặt xe</h1>
      <form onSubmit={handleSubmit}>
        <fieldset disabled={loading} style={{ border: 0, padding: 0, margin: 0 }}>
          <LocationPickerFieldset
            legend="Điểm đón (Pickup)"
            selectId="pickup"
            addressLabel="Địa chỉ đón"
            selectedId={pickupId}
            onSelectChange={setPickupId}
            custom={customPickup}
            onCustomChange={setCustomPickup}
          />
          <LocationPickerFieldset
            legend="Điểm đến (Dropoff)"
            selectId="dropoff"
            addressLabel="Địa chỉ đến"
            selectedId={dropoffId}
            onSelectChange={setDropoffId}
            custom={customDropoff}
            onCustomChange={setCustomDropoff}
          />
        </fieldset>

        {error && <p role="alert">{error}</p>}
        <p>
          <button type="submit" disabled={loading}>
            {loading ? 'Đang tìm báo giá...' : 'Đặt xe & Nhận báo giá'}
          </button>
        </p>
      </form>

      <p>
        <Link to="/wallet">Ví của tôi</Link>{' | '}
        <Link to="/rider" state={{ showHome: true }}>Về trang Rider</Link>
      </p>
    </main>
  );
}
