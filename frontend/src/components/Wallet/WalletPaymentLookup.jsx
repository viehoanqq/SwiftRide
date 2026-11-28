import { Link } from 'react-router-dom';
import { money } from '../../utils/format';

export default function WalletPaymentLookup({
  lookupPaymentId,
  setLookupPaymentId,
  paymentLoading,
  paymentError,
  selectedPayment,
  onSubmit,
}) {
  return (
    <section>
      <h2>Tra cứu giao dịch theo Payment ID (GET /payments/&#123;id&#125;)</h2>
      <form onSubmit={onSubmit}>
        <label htmlFor="wallet-payment-id">Mã giao dịch (Payment ID) </label>
        <input
          id="wallet-payment-id"
          type="text"
          size="40"
          placeholder="Nhập hoặc chọn từ bảng bút toán bên dưới"
          value={lookupPaymentId}
          onChange={e => setLookupPaymentId(e.target.value)}
          required
        />{' '}
        <button type="submit" disabled={paymentLoading}>
          {paymentLoading ? 'Đang tải...' : 'Xem giao dịch'}
        </button>
      </form>

      {paymentError && <p role="alert">{paymentError}</p>}

      {selectedPayment && (
        <fieldset>
          <legend>Chi tiết giao dịch {selectedPayment.id}</legend>
          <p>Mã giao dịch (Payment ID): <code>{selectedPayment.id}</code></p>
          <p>
            Mã chuyến đi (Trip ID):{' '}
            <Link to={`/rider/trips/${selectedPayment.tripId}`}>
              <code>{selectedPayment.tripId}</code>
            </Link>
          </p>
          <p>Số tiền: <strong>{money(selectedPayment.amount)}</strong></p>
          <p>Phương thức: <code>{selectedPayment.method}</code></p>
          <p>Trạng thái: <strong>{selectedPayment.status}</strong></p>
          <p>Tài xế nhận: {money(selectedPayment.driverAmount)} | Phí nền tảng: {money(selectedPayment.platformAmount)}</p>
          <p>Số lần thử (AttemptCount): {selectedPayment.attemptCount}</p>
          {selectedPayment.failureReason && (
            <p>Lý do thất bại: <code>{selectedPayment.failureReason}</code></p>
          )}
        </fieldset>
      )}
    </section>
  );
}
