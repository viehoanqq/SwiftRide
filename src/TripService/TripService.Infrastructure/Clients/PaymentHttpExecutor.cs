using System.Text.Json;
using SwiftRide.Contracts.Payments;
using TripService.Application.Exceptions;

namespace TripService.Infrastructure.Clients;

internal sealed class PaymentHttpExecutor(HttpClient httpClient)
{
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(3);

    public async Task<T> SendAsync<T>(
        HttpRequestMessage httpRequest,
        CancellationToken cancellationToken,
        Func<HttpResponseMessage, CancellationToken, Task<T>> handleResponse)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        try
        {
            using var response = await httpClient.SendAsync(
                httpRequest,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token);
            return await handleResponse(response, timeout.Token);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new DownstreamException(
                504,
                PaymentErrorCodes.PaymentTimeout,
                "Payment không phản hồi trong thời gian cho phép.");
        }
        catch (HttpRequestException)
        {
            throw new DownstreamException(
                502,
                PaymentErrorCodes.PaymentUnavailable,
                "Không thể kết nối đến Payment.");
        }
        catch (JsonException)
        {
            throw new DownstreamException(
                502,
                PaymentErrorCodes.InvalidPaymentResponse,
                "Payment trả về JSON không hợp lệ.");
        }
        catch (NotSupportedException)
        {
            throw new DownstreamException(
                502,
                PaymentErrorCodes.InvalidPaymentResponse,
                "Định dạng phản hồi Payment không hợp lệ.");
        }
    }
}
