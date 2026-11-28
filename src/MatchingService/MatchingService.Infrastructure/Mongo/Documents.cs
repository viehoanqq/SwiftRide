using MatchingService.Domain.Enums;
using MongoDB.Driver.GeoJsonObjectModel;

namespace MatchingService.Infrastructure.Mongo;

// Collection "drivers": vị trí và trạng thái tài xế. _id = UserId của tài xế bên Trip Service.
public class DriverDocument
{
    public string Id { get; set; } = null!;
    public string Name { get; set; } = null!;
    public DriverStatus Status { get; set; }
    public string? StatusTripId { get; set; }
    public DateTime? LastTripEventAt { get; set; }
    public List<string> ClosedTripIds { get; set; } = [];
    // GeoJSON Point, tọa độ theo thứ tự [lng, lat]; có index 2dsphere.
    public GeoJsonPoint<GeoJson2DGeographicCoordinates>? Location { get; set; }
    public DateTime UpdatedAt { get; set; }
}
