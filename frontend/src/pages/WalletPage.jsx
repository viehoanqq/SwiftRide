import { useCallback, useState } from 'react';
import { Link } from 'react-router-dom';
import { walletApi } from '../api/walletApi';
import { paymentApi } from '../api/paymentApi';
import { getErrorMessage } from '../api/client';
import usePolling from '../hooks/usePolling';
import { useAuth } from '../auth/AuthContext';
import { homeOf } from '../auth/ProtectedRoute';
import { money } from '../utils/format';
import WalletPaymentLookup from '../components/Wallet/WalletPaymentLookup';
import WalletLedgerTable from '../components/Wallet/WalletLedgerTable';

export default function WalletPage() {
  const { user, logout } = useAuth();
  const load = useCallback(signal => walletApi.getMyWallet(signal), []);
  const { data: wallet, loading, error, refresh: loadWallet } = usePolling(load, false);

  const [lookupPaymentId, setLookupPaymentId] = useState('');
  const [selectedPayment, setSelectedPayment] = useState(null);
  const [paymentLoading, setPaymentLoading] = useState(false);
  const [paymentError, setPaymentError] = useState('');

  const isRider = user?.role === 'Rider';
  const backLink = homeOf(user?.role);
  const backState = isRider ? { showHome: true } : undefined;
  const entries = wallet?.entries ?? [];

  const fetchPaymentDetail = async id => {
    const trimmed = (id || '').trim();
    if (!trimmed) return;
    setPaymentLoading(true);
    setPaymentError('');
    try {
      setSelectedPayment(await paymentApi.getById(trimmed));
    } catch (err) {
      setSelectedPayment(null);
      setPaymentError(getErrorMessage(err));
    } finally {
      setPaymentLoading(false);
    }
  };

  return (
    <main>
      <h1>Ví của tôi — {user?.name} ({user?.role})</h1>
      <p>
        <Link to={backLink} state={backState}>← Quay lại trang chính</Link>{' | '}
        <button type="button" disabled={loading} onClick={() => loadWallet()}>Tải lại</button>{' '}
        <button type="button" onClick={logout}>Đăng xuất</button>
      </p>

      {loading && <p>Đang tải thông tin ví...</p>}

      {!loading && error && (
        <div role="alert">
          <p>{error}</p>
          <button type="button" onClick={() => loadWallet()}>Thử lại</button>
        </div>
      )}

      {!loading && !error && wallet && (
        <>
          <section>
            <fieldset>
              <legend>Số dư hiện tại</legend>
              <p><strong>{money(wallet.balance ?? 0)}</strong></p>
            </fieldset>
          </section>

          {isRider && (
            <WalletPaymentLookup
              lookupPaymentId={lookupPaymentId}
              setLookupPaymentId={setLookupPaymentId}
              paymentLoading={paymentLoading}
              paymentError={paymentError}
              selectedPayment={selectedPayment}
              onSubmit={e => {
                e.preventDefault();
                fetchPaymentDetail(lookupPaymentId);
              }}
            />
          )}

          <WalletLedgerTable
            entries={entries}
            isRider={isRider}
            paymentLoading={paymentLoading}
            onInspectPayment={paymentId => {
              setLookupPaymentId(paymentId);
              fetchPaymentDetail(paymentId);
            }}
          />
        </>
      )}
    </main>
  );
}
