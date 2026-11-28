import client from './client';

export const logsApi = {
  getAll: (limit = 5, signal) =>
    client.get('/logs', { params: { limit }, signal }).then(res => res.data),
  clearAll: () =>
    client.post('/logs/clear').then(res => res.data),
};
