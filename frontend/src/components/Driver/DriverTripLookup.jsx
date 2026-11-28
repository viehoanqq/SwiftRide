import { Link } from 'react-router-dom';

export default function DriverTripLookup({
  lookupTripId,
  setLookupTripId,
  recentTrips,
  onSubmit,
}) {
  return (
    <section>
      <h2>Tra cứu chuyến đi đã thực hiện</h2>
      <form onSubmit={onSubmit}>
        <label htmlFor="driver-lookup-trip">Mã chuyến (Trip ID) </label>
        <input
          id="driver-lookup-trip"
          type="text"
          size="40"
          placeholder="Nhập Trip ID để xem kết quả thanh toán / hoàn tiền"
          value={lookupTripId}
          onChange={e => setLookupTripId(e.target.value)}
          required
        />{' '}
        <button type="submit">Mở chuyến</button>
      </form>

      {recentTrips.length > 0 && (
        <>
          <p>Các chuyến gần đây trên trình duyệt này:</p>
          <ul>
            {recentTrips.map(item => (
              <li key={item.id}>
                <Link to={`/driver/trips/${item.id}`}><code>{item.id}</code></Link>
                {item.pickupAddress && item.dropoffAddress
                  ? ` — ${item.pickupAddress} → ${item.dropoffAddress}`
                  : ''}
                {item.status ? ` (${item.status})` : ''}
              </li>
            ))}
          </ul>
        </>
      )}
    </section>
  );
}
