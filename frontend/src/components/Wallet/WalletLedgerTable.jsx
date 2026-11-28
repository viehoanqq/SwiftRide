import { money } from '../../utils/format';

const ENTRY_TYPE_LABELS = {
  0: 'CHARGE (Thanh toán / Thu nhập)',
  1: 'REFUND (Hoàn tiền)',
  CHARGE: 'CHARGE (Thanh toán / Thu nhập)',
  REFUND: 'REFUND (Hoàn tiền)',
};

export default function WalletLedgerTable({ entries, isRider, paymentLoading, onInspectPayment }) {
  return (
    <section>
      <h2>Lịch sử bút toán ({entries.length})</h2>

      {entries.length === 0 ? (
        <p>Chưa có bút toán nào trong ví.</p>
      ) : (
        <table border="1" cellPadding="8" cellSpacing="0">
          <thead>
            <tr>
              <th>Thời gian</th>
              <th>Loại bút toán</th>
              <th>Số tiền (+/-)</th>
              <th>Mã giao dịch (Payment ID)</th>
              {isRider && <th>Thao tác</th>}
            </tr>
          </thead>
          <tbody>
            {entries.map((entry, index) => {
              const amount = Number(entry.amount ?? 0);
              const isPositive = amount >= 0;
              const typeLabel = ENTRY_TYPE_LABELS[entry.entryType] ?? String(entry.entryType);

              return (
                <tr key={`${entry.paymentId}-${entry.entryType}-${index}`}>
                  <td>{new Date(entry.createdAt).toLocaleString('vi-VN')}</td>
                  <td>{typeLabel}</td>
                  <td>
                    <strong>
                      {isPositive ? `+${money(amount)}` : `-${money(Math.abs(amount))}`}
                    </strong>
                  </td>
                  <td><code>{entry.paymentId}</code></td>
                  {isRider && (
                    <td>
                      <button
                        type="button"
                        disabled={paymentLoading}
                        onClick={() => onInspectPayment(entry.paymentId)}
                      >
                        Chi tiết
                      </button>
                    </td>
                  )}
                </tr>
              );
            })}
          </tbody>
        </table>
      )}
    </section>
  );
}
