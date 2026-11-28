export const REASON_OPTIONS = [
  {
    value: 'APPROVED_CUSTOMER_REFUND',
    label: 'APPROVED_CUSTOMER_REFUND — Yêu cầu hoàn tiền của khách đã được duyệt',
  },
  {
    value: 'INVALID_TRIP_CHARGE',
    label: 'INVALID_TRIP_CHARGE — Khoản thu chuyến đi không hợp lệ sau đối soát',
  },
];

export default function RefundApprovalSection({
  tripId,
  setTripId,
  reasonCode,
  setReasonCode,
  evidenceReference,
  setEvidenceReference,
  submitting,
  refundError,
  refundResult,
  onSubmit,
}) {
  return (
    <section>
      <h2>1. Duyệt bồi thường / Hoàn tiền chuyến đi (Refund Saga)</h2>
      <p>
        Chỉ áp dụng cho chuyến đã thanh toán thành công (<code>Paid</code> / Payment <code>SUCCEEDED</code>)
        hoặc cần thử lại bồi thường (<code>RefundNeedsAttention</code> với cùng lý do và mã bằng chứng).
      </p>

      <form onSubmit={onSubmit}>
        <fieldset disabled={submitting}>
          <legend>Form phê duyệt hoàn tiền (POST /trips/&#123;id&#125;/refund-approval)</legend>
          <div>
            <label htmlFor="refund-trip-id">Mã chuyến đi (Trip ID) </label>
            <input
              id="refund-trip-id"
              type="text"
              size="42"
              placeholder="Ví dụ: 5222c0d1-e1e4-496e-8e2b-c882e56f602c"
              value={tripId}
              onChange={e => setTripId(e.target.value)}
              required
            />
          </div>
          <div>
            <label htmlFor="refund-reason">Mã lý do (Reason Code) </label>
            <select
              id="refund-reason"
              value={reasonCode}
              onChange={e => setReasonCode(e.target.value)}
            >
              {REASON_OPTIONS.map(opt => (
                <option key={opt.value} value={opt.value}>{opt.label}</option>
              ))}
            </select>
          </div>
          <div>
            <label htmlFor="refund-evidence">Mã hồ sơ / Bằng chứng (Evidence Reference) </label>
            <input
              id="refund-evidence"
              type="text"
              size="32"
              maxLength={200}
              placeholder="Ví dụ: case-001"
              value={evidenceReference}
              onChange={e => setEvidenceReference(e.target.value)}
              required
            />
          </div>
          <p>
            <button type="submit" disabled={submitting}>
              {submitting ? 'Đang gửi lệnh hoàn tiền...' : 'Duyệt hoàn tiền'}
            </button>
          </p>
        </fieldset>
      </form>

      {refundError && <p role="alert">Lỗi: {refundError}</p>}

      {refundResult && (
        <fieldset>
          <legend>Kết quả phê duyệt bồi thường</legend>
          <p>Mã chuyến: <code>{refundResult.tripId}</code></p>
          <p>Trạng thái mới của chuyến: <strong>{refundResult.status}</strong></p>
          <p>Lý do: <code>{refundResult.reasonCode}</code></p>
          <p>Hồ sơ bằng chứng: <code>{refundResult.evidenceReference}</code></p>
          <p>Thời điểm duyệt: {refundResult.at}</p>
          <p>
            Hệ thống đã ghi nhận quyết định bồi thường và phát lệnh <code>RefundPayment</code> qua RabbitMQ.
            Rider và Driver có thể mở trang chi tiết chuyến hoặc Ví để xem trạng thái chuyển sang <code>Refunded</code>.
          </p>
        </fieldset>
      )}
    </section>
  );
}
