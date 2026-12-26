# Load zones from GeoJSON

The library does not read GeoJSON itself, but a short function is enough. GeoJSON puts longitude first and `GeoPoint` takes
latitude first, so the function names the arguments. It reads a `Polygon` or a `MultiPolygon`, with holes:

```csharp
using System.Text.Json;
using Geohash;

static IEnumerable<GeoPolygon> FromGeoJson(string geometry)
{
    var json = JsonDocument.Parse(geometry).RootElement;
    string parts = json.GetProperty("coordinates").GetRawText();
    if (json.GetProperty("type").GetString() == "Polygon") parts = $"[{parts}]"; // like a MultiPolygon with one part

    foreach (var part in JsonSerializer.Deserialize<double[][][][]>(parts)!)
    {
        var rings = part.Select(ring => ring.Select(position => new GeoPoint(Longitude: position[0], Latitude: position[1])));
        yield return new GeoPolygon(rings.First(), rings.Skip(1)); // the outline, then the holes
    }
}

// For example, rows from a table
var rows = new[]
{
    (Id: 7, Geometry: """
        {"type": "Polygon", "coordinates": [[[0, 51], [1, 51], [1, 52], [0, 52], [0, 51]],
                                            [[0.4, 51.4], [0.6, 51.4], [0.6, 51.6], [0.4, 51.6], [0.4, 51.4]]]}
        """),
};

var zones = new ZoneIndex<int>(rows.SelectMany(row => FromGeoJson(row.Geometry).Select(polygon => (row.Id, polygon))));

Console.WriteLine(zones.Contains(51.2, 0.2)); // in the zone
Console.WriteLine(zones.Contains(51.5, 0.5)); // in the hole
```

```text
True
False
```

The parts of a `MultiPolygon` share one id, and `Find` returns that id only once. The function takes a geometry, not a whole
`Feature`: for a `Feature`, pass its `geometry` property.

Build the index once and share it, for example as a singleton. If a zone changes, build a new index and replace the old one.
