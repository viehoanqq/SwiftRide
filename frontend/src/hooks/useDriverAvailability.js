import { useState } from 'react';
import { availabilityApi } from '../api/availabilityApi';
import { getErrorMessage } from '../api/client';
import { places } from '../data/places';

export default function useDriverAvailability(refresh, setActionError) {
  const [placeId, setPlaceId] = useState(places[0].id);
  const [customLat, setCustomLat] = useState(String(places[0].lat));
  const [customLng, setCustomLng] = useState(String(places[0].lng));
  const [availSubmitting, setAvailSubmitting] = useState(false);
  const [availMessage, setAvailMessage] = useState('');

  const handleSetOnline = async e => {
    e.preventDefault();
    if (availSubmitting) return;
    setActionError('');
    setAvailMessage('');

    const selected = placeId === 'custom' ? null : places.find(p => p.id === placeId);
    const lat = selected ? selected.lat : Number(customLat);
    const lng = selected ? selected.lng : Number(customLng);
    if (!Number.isFinite(lat) || !Number.isFinite(lng) || lat < -90 || lat > 90 || lng < -180 || lng > 180) {
      setActionError('Tọa độ không hợp lệ (-90 <= lat <= 90, -180 <= lng <= 180).');
      return;
    }

    setAvailSubmitting(true);
    try {
      await availabilityApi.setOnline(lat, lng);
      setAvailMessage(`Đã bật nhận chuyến tại tọa độ (${lat}, ${lng}).`);
      await refresh();
    } catch (err) {
      setActionError(getErrorMessage(err));
    } finally {
      setAvailSubmitting(false);
    }
  };

  const handleSetOffline = async () => {
    if (availSubmitting) return;
    setActionError('');
    setAvailMessage('');
    setAvailSubmitting(true);
    try {
      await availabilityApi.setOffline();
      setAvailMessage('Đã tắt trạng thái nhận chuyến (Offline).');
      await refresh();
    } catch (err) {
      setActionError(getErrorMessage(err));
    } finally {
      setAvailSubmitting(false);
    }
  };

  return {
    placeId, setPlaceId, customLat, setCustomLat, customLng, setCustomLng,
    availSubmitting, availMessage, setAvailMessage, handleSetOnline, handleSetOffline,
  };
}
