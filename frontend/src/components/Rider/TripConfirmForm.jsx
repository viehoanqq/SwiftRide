export const CARD_TOKEN_OPTIONS = [
  {
    value: 'test-card-approved',
    label: 'test-card-approved — Cổng thẻ chấp nhận (Paid / SUCCEEDED)',
  },
  {
    value: 'test-card-declined',
    label: 'test-card-declined — Thẻ bị từ chối (PaymentFailed / CARD_DECLINED)',
  },
  {
    value: 'test-card-unknown',
    label: 'test-card-unknown — Chưa rõ kết quả, treo chờ đối soát (PaymentPending / PENDING)',
  },
  {
    value: 'custom',
    label: '-- Tự nhập CardToken khác --',
  },
];

export default function TripConfirmForm({
  submitting,
  error,
  paymentMethod,
  setPaymentMethod,
  cardTokenOption,
  setCardTokenOption,
  customCardToken,
  setCustomCardToken,
  onConfirm,
}) {
  return (
    <fieldset disabled={submitting || !!error}>
      <legend>Xác nhận báo giá (POST /trips/&#123;id&#125;/confirm)</legend>
      <div>
        <label htmlFor="payment-method">Phương thức thanh toán </label>
        <select
          id="payment-method"
          value={paymentMethod}
          onChange={e => setPaymentMethod(e.target.value)}
        >
          <option value="WALLET">Ví điện tử (WALLET)</option>
          <option value="CARD">Thẻ giả lập (CARD)</option>
        </select>
      </div>

      {paymentMethod === 'CARD' && (
        <div>
          <label htmlFor="card-token-select">Token thẻ giả lập (CardToken) </label>
          <select
            id="card-token-select"
            value={cardTokenOption}
            onChange={e => setCardTokenOption(e.target.value)}
          >
            {CARD_TOKEN_OPTIONS.map(opt => (
              <option key={opt.value} value={opt.value}>{opt.label}</option>
            ))}
          </select>
          {cardTokenOption === 'custom' && (
            <div>
              <label htmlFor="custom-card-token">Nhập CardToken </label>
              <input
                id="custom-card-token"
                type="text"
                size="32"
                maxLength={100}
                placeholder="Ví dụ: test-card-approved"
                value={customCardToken}
                onChange={e => setCustomCardToken(e.target.value)}
              />
            </div>
          )}
        </div>
      )}

      <p>
        <button type="button" onClick={() => onConfirm(true)}>Đồng ý & Tìm tài xế</button>{' '}
        <button type="button" onClick={() => onConfirm(false)}>Từ chối (Hủy chuyến)</button>
      </p>
    </fieldset>
  );
}
