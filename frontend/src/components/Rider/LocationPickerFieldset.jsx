import { places } from '../../data/places';

export default function LocationPickerFieldset({
  legend,
  selectId,
  addressLabel,
  selectedId,
  onSelectChange,
  custom,
  onCustomChange,
}) {
  return (
    <fieldset>
      <legend>{legend}</legend>
      <div>
        <label htmlFor={selectId}>Chọn địa điểm </label>
        <select
          id={selectId}
          value={selectedId}
          onChange={event => onSelectChange(event.target.value)}
        >
          {places.map(place => (
            <option key={place.id} value={place.id}>
              {place.address} ({place.lat}, {place.lng})
            </option>
          ))}
          <option value="custom">-- Tự nhập địa chỉ & tọa độ --</option>
        </select>
      </div>
      {selectedId === 'custom' && (
        <div>
          <div>
            <label>
              {addressLabel}{' '}
              <input
                type="text"
                size="35"
                value={custom.address}
                onChange={e => onCustomChange({ ...custom, address: e.target.value })}
                required
              />
            </label>
          </div>
          <div>
            <label>
              Vĩ độ (Lat){' '}
              <input
                type="number"
                step="any"
                value={custom.lat}
                onChange={e => onCustomChange({ ...custom, lat: e.target.value })}
                required
              />
            </label>{' '}
            <label>
              Kinh độ (Lng){' '}
              <input
                type="number"
                step="any"
                value={custom.lng}
                onChange={e => onCustomChange({ ...custom, lng: e.target.value })}
                required
              />
            </label>
          </div>
        </div>
      )}
    </fieldset>
  );
}
