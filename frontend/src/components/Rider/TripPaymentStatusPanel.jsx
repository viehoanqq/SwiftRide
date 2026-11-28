import { money } from '../../utils/format';

export default function TripPaymentStatusPanel({
  trip,
  paymentInfo,
  paymentLoading,
  paymentError,
  paidAmount,
  methodDisplay,
  directPaymentLoading,
  directPaymentError,
  directPayment,
  onLoadPaymentById,
}) {
  return (
    <>
      {trip.status === 'PaymentPending' && (
        <fieldset>
          <legend>Đang xử lý thanh toán (PaymentPending)</legend>
          <p>Chuyến đã kết thúc, hệ thống đang xử lý thanh toán (Saga qua RabbitMQ).</p>
          {paymentInfo?.status === 'PENDING' && (
            <p>
              Trạng thái Payment: <code>PENDING</code> (chưa có kết quả cuối từ cổng thẻ giả lập, đang chờ đối soát).
            </p>
          )}
          {paymentInfo?.id && <p>Mã tham chiếu Payment: <code>{paymentInfo.id}</code></p>}
        </fieldset>
      )}

      {trip.status === 'Paid' && paymentInfo?.status !== 'REFUNDED' && (
        <fieldset>
          <legend>Đã thanh toán (Paid)</legend>
          {paymentLoading && <p>Đang tải chi tiết thanh toán...</p>}
          {paymentError && <p role="alert">{paymentError}</p>}
          <p>Số tiền đã thanh toán: <strong>{paidAmount != null ? money(paidAmount) : '—'}</strong></p>
          <p>Phương thức thanh toán: <strong>{methodDisplay}</strong></p>
          {paymentInfo && (
            <>
              <p>Mã giao dịch (Payment ID): <code>{paymentInfo.id}</code></p>
              <p>Trạng thái giao dịch: <code>{paymentInfo.status}</code> (Số lần thử: {paymentInfo.attemptCount})</p>
              <p>
                <button
                  type="button"
                  disabled={directPaymentLoading}
                  onClick={() => onLoadPaymentById(paymentInfo.id)}
                >
                  {directPaymentLoading ? 'Đang tra cứu...' : 'Tra cứu biên lai theo Payment ID (GET /payments/{id})'}
                </button>
              </p>
            </>
          )}
        </fieldset>
      )}

      {trip.status === 'PaymentFailed' && (
        <fieldset>
          <legend>Thanh toán thất bại (PaymentFailed)</legend>
          {paymentLoading && <p>Đang tải nguyên nhân lỗi thanh toán...</p>}
          {paymentError && <p role="alert">{paymentError}</p>}
          <p>Thanh toán thất bại; tài khoản của bạn chưa bị trừ tiền.</p>
          {!paymentLoading && (
            <p>
              Lý do thất bại (failureReason):{' '}
              <strong>
                {paymentInfo?.failureReason === 'INSUFFICIENT_FUNDS'
                  ? 'Ví không đủ tiền để thanh toán chuyến đi (INSUFFICIENT_FUNDS).'
                  : paymentInfo?.failureReason === 'CARD_DECLINED'
                    ? 'Thẻ bị từ chối thanh toán (CARD_DECLINED).'
                    : paymentInfo?.failureReason || 'Không có thông tin chi tiết lỗi từ cổng thanh toán.'}
              </strong>
            </p>
          )}
          {paymentInfo?.id && <p>Mã giao dịch: <code>{paymentInfo.id}</code></p>}
        </fieldset>
      )}

      {trip.status === 'RefundPending' && (
        <fieldset>
          <legend>Đang xử lý hoàn tiền (RefundPending)</legend>
          <p>Yêu cầu bồi thường đã được phê duyệt, hệ thống đang xử lý hoàn tiền.</p>
          <p>Mã tham chiếu chuyến (Trip ID): <code>{trip.id}</code></p>
          {paymentInfo?.id && <p>Mã tham chiếu giao dịch (Payment ID): <code>{paymentInfo.id}</code></p>}
        </fieldset>
      )}

      {(trip.status === 'Refunded' || paymentInfo?.status === 'REFUNDED') && (
        <fieldset>
          <legend>Đã hoàn tiền (Refunded)</legend>
          <p>
            Giao dịch đã được hoàn tiền thành công:{' '}
            <strong>{money(paymentInfo?.amount ?? trip.fare?.price ?? 0)}</strong>.
          </p>
          <p>Mã tham chiếu chuyến (Trip ID): <code>{trip.id}</code></p>
          {paymentInfo?.id && <p>Mã tham chiếu giao dịch (Payment ID): <code>{paymentInfo.id}</code></p>}
        </fieldset>
      )}

      {trip.status === 'RefundNeedsAttention' && (
        <fieldset>
          <legend>Hoàn tiền cần hỗ trợ xử lý (RefundNeedsAttention)</legend>
          <p>Hoàn tiền chưa thể thực hiện tự động, cần nhân sự hỗ trợ kiểm tra xử lý.</p>
          <p>Mã tham chiếu chuyến (Trip ID): <code>{trip.id}</code></p>
          {paymentInfo?.id && <p>Mã tham chiếu giao dịch (Payment ID): <code>{paymentInfo.id}</code></p>}
        </fieldset>
      )}

      {directPaymentError && <p role="alert">{directPaymentError}</p>}
      {directPayment && (
        <fieldset>
          <legend>Biên lai chi tiết (GET /payments/{directPayment.id})</legend>
          <p>Payment ID: <code>{directPayment.id}</code></p>
          <p>Trip ID: <code>{directPayment.tripId}</code></p>
          <p>Tổng số tiền: <strong>{money(directPayment.amount)}</strong></p>
          <p>Phương thức: <code>{directPayment.method}</code> | Trạng thái: <code>{directPayment.status}</code></p>
          <p>Tài xế nhận: {money(directPayment.driverAmount)} | Phí nền tảng: {money(directPayment.platformAmount)}</p>
          <p>Số lần xử lý (AttemptCount): {directPayment.attemptCount}</p>
          {directPayment.failureReason && <p>Lý do lỗi: <code>{directPayment.failureReason}</code></p>}
        </fieldset>
      )}
    </>
  );
}
