// Does your nearby search or zone check lose results? This file compares YOUR code with a scan over all places.
// It needs no NuGet package and works for any implementation: SQL, geohash, bounding box, a library.
//
// How to use it
//   1. Replace the bodies of YourSearch and YourZoneCheck below with calls to your code. Return null to skip one of them.
//   2. .NET 10 SDK:  dotnet run check-search.cs     (add a line  #:project ../MyApp/MyApp.csproj  at the top to reach your code)
//      .NET 8 or 9:  use this file as Program.cs of an empty console project.
//   Exit code 0: nothing lost and nothing wrong. Exit code 1: see the output.
//
// As delivered it tests two common hand-written versions. They are right in Greenwich, Berlin and Tromsø, and wrong at the date line.
// If you have no data near longitude 180 and only Fiji fails, your code is fine for you.
//
// Source: https://github.com/postlagerkarte/geohash-dotnet (MIT)

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

double[] radii = { 1_000, 5_000 };   // meters: use the radii of your application, including the largest

// ---------------------------------------------------------------------------------------------------------------------------------
// Called once with all places: fill your table or index here. Return a function that gets (latitude, longitude, meters) and returns
// the ids of the places within that distance.
static Func<double, double, double, IEnumerable<int>>? YourSearch(Place[] places)
{
    // Example: bounding box, then the exact distance.
    return (lat, lng, meters) =>
    {
        double dLat = meters / 111_000, dLng = dLat / Math.Cos(lat * Math.PI / 180);
        return places
            .Where(p => p.Lat >= lat - dLat && p.Lat <= lat + dLat && p.Lng >= lng - dLng && p.Lng <= lng + dLng)
            .Where(p => Meters(lat, lng, p.Lat, p.Lng) <= meters)
            .Select(p => p.Id);
    };
}

// Called once per zone with its corners, first corner not repeated. Return a function that tells if (latitude, longitude) is inside.
static Func<double, double, bool>? YourZoneCheck((double Lat, double Lng)[] corners)
{
    // Example: ray casting.
    return (lat, lng) => RayCast(corners, lat, lng);
}
// ---------------------------------------------------------------------------------------------------------------------------------

var areas = new (string Name, double Lat, double Lng)[]
{
    ("Greenwich, longitude 0", 51.48, 0), ("Berlin", 52.52, 13.40), ("Tromsø, far north", 69.65, 18.96), ("Fiji, longitude 180", -16.80, 180),
};
var random = new Random(1);
bool failed = false, testedSearch = false, testedZones = false;

// The distance formulas in use differ by up to about 0.6% (sphere or ellipsoid). Places within 1% of the radius are not judged.
const double Tolerance = 0.01;
const int PlacesPerTest = 2_000, SearchesPerTest = 40, PointsPerZone = 5_000;

// ---- Part 1: nearby search

var tests = areas.SelectMany(a => radii.Select(r => (Area: a, Radius: r, Spread: Math.Max(r, 5_000)))).ToArray();
var all = tests.SelectMany(t => Enumerable.Range(0, PlacesPerTest).Select(_ => Near(t.Area.Lat, t.Area.Lng, t.Spread + t.Radius)))
    .Select((p, i) => new Place(i, p.Lat, p.Lng)).ToArray();

if (YourSearch(all) is { } search)
{
    testedSearch = true;
    Console.WriteLine($"NEARBY SEARCH: {all.Length} places, {SearchesPerTest} searches per line");
    foreach (var (area, radius, spread) in tests)
    {
        int expected = 0, lost = 0, wrong = 0;
        string example = "";
        for (int s = 0; s < SearchesPerTest; s++)
        {
            var (lat, lng) = Near(area.Lat, area.Lng, spread);
            var found = search(lat, lng, radius).ToHashSet();
            foreach (var p in all)
            {
                double meters = Meters(lat, lng, p.Lat, p.Lng);
                bool mustBeFound = meters <= radius * (1 - Tolerance), mustNotBeFound = meters >= radius * (1 + Tolerance);
                if (mustBeFound) expected++;
                if (mustBeFound && !found.Contains(p.Id)) lost++;
                else if (mustNotBeFound && found.Contains(p.Id)) wrong++;
                else continue;

                if (example == "")
                    example = $"         search at ({lat:F5}, {lng:F5}), {radius} m: place {p.Id} at ({p.Lat:F5}, {p.Lng:F5}) is {meters:F0} m away and was "
                        + (mustBeFound ? "not returned" : "returned");
            }
        }
        Report(lost + wrong == 0, $"{area.Name}, {radius} m", $"lost {lost} of {expected} ({Percent(lost, expected)}), too far away {wrong}", example);
    }
}
else Console.WriteLine("NEARBY SEARCH: skipped");

// ---- Part 2: point in polygon

// One island-sized shape that is not convex, moved to each area.
var shape = new (double Lat, double Lng)[] { (-0.2, -0.2), (-0.2, 0.2), (0.1, 0.2), (-0.1, 0.05), (0.2, -0.1) };
Console.WriteLine();
foreach (var area in areas)
{
    if (YourZoneCheck(shape.Select(c => (area.Lat + c.Lat, Wrap(area.Lng + c.Lng))).ToArray()) is not { } isInside) continue;
    if (!testedZones) Console.WriteLine($"POINT IN POLYGON: {PointsPerZone} points per line");
    testedZones = true;

    int judged = 0, errors = 0;
    string example = "";
    for (int i = 0; i < PointsPerZone; i++)
    {
        // The right answer comes from the shape at longitude 0, where nothing jumps.
        double y = (random.NextDouble() - 0.5) * 0.6, x = (random.NextDouble() - 0.5) * 0.6;
        if (NearEdge(shape, y, x)) continue; // edges can be straight on the map or on the globe: too close to judge
        judged++;
        double lat = area.Lat + y, lng = Wrap(area.Lng + x);
        bool expected = RayCast(shape, y, x);
        if (isInside(lat, lng) == expected) continue;
        errors++;
        if (example == "") example = $"         ({lat:F5}, {lng:F5}) is {(expected ? "inside" : "outside")}, your code says {(expected ? "outside" : "inside")}";
    }
    Report(errors == 0, area.Name, $"wrong {errors} of {judged} ({Percent(errors, judged)})", example);
}
if (!testedZones) Console.WriteLine("POINT IN POLYGON: skipped");

Console.WriteLine();
if (!testedSearch && !testedZones)
{
    Console.WriteLine("RESULT: nothing was tested. Fill in YourSearch or YourZoneCheck.");
    return 1;
}
Console.WriteLine(failed ? "RESULT: some answers are wrong, see the lines with FAIL." : "RESULT: no lost and no wrong results in these tests.");
Console.WriteLine("Not tested: the poles, zones with holes, speed.");
return failed ? 1 : 0;

void Report(bool ok, string name, string text, string example)
{
    failed |= !ok;
    Console.WriteLine($"  {(ok ? "ok  " : "FAIL")}  {name,-34} {text}");
    if (!ok) Console.WriteLine(example);
}

(double Lat, double Lng) Near(double lat, double lng, double meters)
{
    double y = (random.NextDouble() * 2 - 1) * meters / 111_195, x = (random.NextDouble() * 2 - 1) * meters / 111_195;
    return (lat + y, Wrap(lng + x / Math.Cos(lat * Math.PI / 180)));
}

static string Percent(int part, int total) => total == 0 ? "-" : part > 0 && part < 0.0005 * total ? "< 0.1%" : $"{100.0 * part / total:F1}%";

static double Wrap(double lng) => lng >= 180 ? lng - 360 : lng < -180 ? lng + 360 : lng;

// Haversine on a sphere. It needs no special case at the date line.
static double Meters(double lat1, double lng1, double lat2, double lng2)
{
    const double Rad = Math.PI / 180;
    double a = Math.Sin((lat2 - lat1) * Rad / 2), b = Math.Sin((lng2 - lng1) * Rad / 2);
    return 2 * 6_371_008.8 * Math.Asin(Math.Min(1, Math.Sqrt(a * a + Math.Cos(lat1 * Rad) * Math.Cos(lat2 * Rad) * b * b)));
}

static bool RayCast((double Lat, double Lng)[] c, double lat, double lng)
{
    bool inside = false;
    for (int i = 0, j = c.Length - 1; i < c.Length; j = i++)
        if (c[i].Lat > lat != c[j].Lat > lat && lng < (c[j].Lng - c[i].Lng) * (lat - c[i].Lat) / (c[j].Lat - c[i].Lat) + c[i].Lng)
            inside = !inside;
    return inside;
}

static bool NearEdge((double Lat, double Lng)[] c, double lat, double lng)
{
    for (int i = 0, j = c.Length - 1; i < c.Length; j = i++)
    {
        double y = c[i].Lat - c[j].Lat, x = c[i].Lng - c[j].Lng;
        double t = Math.Clamp(((lat - c[j].Lat) * y + (lng - c[j].Lng) * x) / (y * y + x * x), 0, 1);
        double dy = lat - c[j].Lat - t * y, dx = lng - c[j].Lng - t * x;
        if (dy * dy + dx * dx < 0.002 * 0.002) return true;
    }
    return false;
}

record Place(int Id, double Lat, double Lng);
