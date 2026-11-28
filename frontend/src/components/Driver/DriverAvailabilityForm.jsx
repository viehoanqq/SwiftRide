import { places } from '../../data/places';

export default function DriverAvailabilityForm({
  availability,
  loading,
  driverStatus,
  isDriverBusy,
  availSubmitting,
  placeId,
  setPlaceId,
  customLat,
  setCustomLat,
  customLng,
  setCustomLng,
  onSetOnline,
  onSetOffline,
}) {
  return (
    <section>
      <h2>Trạng thái nhận chuyến & Định vị (/availability)</h2>
      {availability ? (
        <p>
          Trạng thái hiện tại: <strong>{availability.status}</strong>
          {availability.location && (
            <> — Vị trí: ({availability.location.lat}, {availability.location.lng})</>
          )}
          {availability.updatedAt && (
            <> — Cập nhật lúc: {new Date(availability.updatedAt).toLocaleString('vi-VN')}</>
          )}
        </p>
      ) : (
        !loading && <p>Trạng thái hiện tại: <strong>Chưa bật nhận chuyến lần nào</strong></p>
      )}

      <form onSubmit={onSetOnline}>
        <fieldset disabled={availSubmitting || isDriverBusy}>
          <legend>Bật / Tắt nhận chuyến</legend>
          <div>
            <label htmlFor="driver-place">Vị trí đứng đón </label>
            <select
              id="driver-place"
              value={placeId}
              onChange={e => setPlaceId(e.target.value)}
            >
              {places.map(place => (
                <option key={place.id} value={place.id}>
                  {place.address} ({place.lat}, {place.lng})
                </option>
              ))}
              <option value="custom">-- Tự nhập tọa độ GPS --</option>
            </select>
          </div>

          {placeId === 'custom' && (
            <div>
              <label>
                Vĩ độ (Lat){' '}
                <input
                  type="number"
                  step="any"
                  value={customLat}
                  onChange={e => setCustomLat(e.target.value)}
                  required
                />
              </label>{' '}
              <label>
                Kinh độ (Lng){' '}
                <input
                  type="number"
                  step="any"
                  value={customLng}
                  onChange={e => setCustomLng(e.target.value)}
                  required
                />
              </label>
            </div>
          )}

          <p>
            <button type="submit" disabled={availSubmitting || isDriverBusy}>
              {driverStatus === 'Available' ? 'Cập nhật vị trí Online' : 'Bật nhận chuyến (Online)'}
            </button>{' '}
            <button
              type="button"
              disabled={availSubmitting || isDriverBusy || !availability || driverStatus === 'Offline'}
              onClick={onSetOffline}
            >
              Tắt nhận chuyến (Offline)
            </button>
          </p>
          {isDriverBusy && <p>Bạn đang thực hiện chuyến đi (Busy), không thể đổi trạng thái Online/Offline.</p>}
        </fieldset>
      </form>
    </section>
  );
}
