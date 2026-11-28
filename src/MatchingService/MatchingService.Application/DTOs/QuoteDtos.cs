namespace MatchingService.Application.DTOs;

public record QuoteLocationDto(double Lat, double Lng);

public record QuoteRequest(
    Guid TripId,
    QuoteLocationDto? Pickup,
    QuoteLocationDto? Dropoff,
    string? PromoCode = null);