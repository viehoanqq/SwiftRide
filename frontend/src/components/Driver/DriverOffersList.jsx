import { Link } from 'react-router-dom';
import { money } from '../../utils/format';

export default function DriverOffersList({ offers, busy, inProgress, error, onRespond }) {
  return (
    <section>
      <h2>Lời mời chuyến ({offers?.length ?? 0})</h2>
      {offers?.length === 0 && (
        <p>Chưa có lời mời. Tài xế cần bật nhận chuyến (Available) và ở gần điểm đón để được ghép.</p>
      )}
      {offers?.map(offer => (
        <fieldset key={offer.offerId}>
          <legend>Chuyến {offer.tripId}</legend>
          <p>Điểm đón: {offer.pickup.address} ({offer.pickup.lat}, {offer.pickup.lng})</p>
          <p>Điểm đến: {offer.dropoff.address} ({offer.dropoff.lat}, {offer.dropoff.lng})</p>
          <p>Giá cước: <strong>{money(offer.price)}</strong></p>
          <p>Khoảng cách đến điểm đón: {offer.distanceToPickupKm} km</p>
          <p>Lời mời lúc: {new Date(offer.createdAt).toLocaleString('vi-VN')}</p>
          <button
            type="button"
            disabled={!!busy || inProgress || !!error}
            onClick={() => onRespond(offer.tripId, 'driver-accept')}
          >
            Nhận chuyến
          </button>{' '}
          <button
            type="button"
            disabled={!!busy || !!error}
            onClick={() => onRespond(offer.tripId, 'driver-reject')}
          >
            Từ chối
          </button>{' '}
          <Link to={`/driver/trips/${offer.tripId}`}>Chi tiết</Link>
          {busy === offer.tripId && <p>Đang xử lý...</p>}
        </fieldset>
      ))}
    </section>
  );
}
