# Your nearby search may lose 9% of its results in Berlin

*I maintain [geohash-dotnet](https://github.com/postlagerkarte/geohash-dotnet), the library used in the program below. Three of the
four fixes at the end do not need it.*

You have a table of places and a database without spatial functions. A user asks what is within 1 km. A common solution uses
geohashes, short strings that each name a rectangle on the Earth:

1. Store the geohash of every place in an indexed column, for example with 6 characters.
2. For a search, take the cell of the user and its 8 neighbors.
3. Load the rows in these 9 cells, calculate the real distance, and drop the rows that are too far away.

```cs
var cell = geohasher.Encode(lat, lng, 6);
var nine = geohasher.GetNeighbors(cell).Values.Append(cell);
// SELECT ... WHERE geohash6 IN (nine cells), then filter by distance
```

Step 3 removes the rows that are too far away. It cannot bring back a row that step 2 never loaded.

## Why it looks right in a test

Every row in the result is correct: it is within 1 km, and its distance is exact. Nothing throws. The missing places are near the
edge of the circle, so the closest ones, which you check first, are there. To see the error, you must compare the result with a
search over all rows.

The radius matters too. With 6 characters, 500 m works in all four places that I measured. 1 km does not work in any of them.

## Why it fails

Picture a grid of 3 by 3 rectangles. The user is somewhere in the middle one. If the user stands at its left edge, there is only
one cell width of loaded area to the left. If the circle reaches further than that, a piece of it is outside the grid.

This gives a simple rule: **the smaller side of a cell must be at least as long as the radius.**

A cell with 6 characters is 1.22 km wide and 0.61 km high at the equator. The height is already too small for 1 km. Even from
the exact center of the middle cell, the grid reaches only 1.5 times 0.61 km, or 0.92 km, to the north. So with these numbers every
search has a gap, wherever the user stands.

The width has a second problem. It shrinks with the cosine of the latitude. A cell with 5 characters is 4.89 km wide at the
equator, 2.97 km in Berlin and 2.43 km in Helsinki. The height stays the same.

![Map of Berlin with a circle of 5 km around a point and the 9 geohash cells of precision 5 around it. The parts of the circle outside the 9 cells are marked: places there are missing from the result.](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/nine-cells-berlin.png)

*A 5 km circle in Berlin and the 9 cells of precision 5. From this position they miss 13% of the circle; the average over many
positions is 8.5%.*

## How much is lost

I ran 400 searches from random positions for each combination, with 1,000 random points around each position. The table shows the
share of the points inside the circle that were not in the 9 cells. "Precision" is the number of characters.

| Radius, precision | Equator | New York | Berlin | Helsinki |
|---|---:|---:|---:|---:|
| 500 m, 6 | 0% | 0% | 0% | 0% |
| 1 km, 6 | 6.9% | 7.3% | 9.1% | 15.2% |
| 2 km, 5 | 0% | 0% | 0% | 0% |
| 5 km, 5 | 0.0% | 2.4% | 8.5% | 18.4% |
| 10 km, 5 | 34.0% | 49.0% | 59.0% | 66.4% |

In the rows with 0% the cells are large enough, and the shortcut finds everything. Nobody who knows the rule would use 5 characters for
10 km; that row shows how fast it gets worse. The 0.0% for 5 km
at the equator is rounded: 4% of those searches lost at least one point, because 4.89 km is a little less than 5 km.

The points are spread evenly. Real places are not, so your share will be different. A city name stands only for its latitude: the
positions are up to one degree north of it, and the longitude makes no difference to the cell size.

## Measure it yourself

Create an empty console project (.NET 8 or later), run `dotnet add package geohash-dotnet`, and paste this:

```csharp
using System.Globalization;
using Geohash;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var geohasher = new Geohasher();
var radiusHasher = new RadiusHasher();
var random = new Random(1);

var cities = new[] { ("Equator", 0.0), ("New York", 40.7), ("Berlin", 52.5), ("Helsinki", 60.2) };
var searches = new[] { (500, 6), (1_000, 6), (2_000, 5), (5_000, 5), (10_000, 5), (20_000, 4) };
long missedByRadiusHasher = 0;

Console.WriteLine("Points missed by the 9 cells / searches that missed at least one point");
Console.WriteLine("meters, precision" + string.Concat(searches.Select(s => $"{s.Item1 + ", " + s.Item2,14}")));

foreach (var (city, cityLat) in cities)
{
    Console.Write($"{city,-17}");
    foreach (var (radius, precision) in searches)
    {
        long inside = 0, missed = 0;
        int badSearches = 0;
        for (int s = 0; s < 400; s++)
        {
            double lat = cityLat + random.NextDouble(), lng = 13 + random.NextDouble();
            string cell = geohasher.Encode(lat, lng, precision);
            var nine = geohasher.GetNeighbors(cell).Values.Append(cell).ToHashSet();
            var covering = radiusHasher.GetHashes(lat, lng, radius, precision);

            // Random points in a box that is a little larger than the circle
            double boxLat = radius / 111_000.0 * 1.05, boxLng = boxLat / Math.Cos((lat + 1) * Math.PI / 180);
            long missedBefore = missed;
            for (int i = 0; i < 1_000; i++)
            {
                double pLat = lat + (random.NextDouble() * 2 - 1) * boxLat;
                double pLng = lng + (random.NextDouble() * 2 - 1) * boxLng;
                if (RadiusHasher.GetDistanceMeters(lat, lng, pLat, pLng) > radius) continue;

                inside++;
                string hash = geohasher.Encode(pLat, pLng, precision);
                if (!nine.Contains(hash)) missed++;
                if (!covering.Contains(hash)) missedByRadiusHasher++;
            }
            if (missed > missedBefore) badSearches++;
        }
        Console.Write($"{$"{100.0 * missed / inside:F1}% / {badSearches / 4.0:F0}%",14}");
    }
    Console.WriteLine();
}
Console.WriteLine($"Points missed by RadiusHasher: {missedByRadiusHasher}");
```

It prints this after a few seconds:

```text
Points missed by the 9 cells / searches that missed at least one point
meters, precision        500, 6       1000, 6       2000, 5       5000, 5      10000, 5      20000, 4
Equator               0.0% / 0%   6.9% / 100%     0.0% / 0%     0.0% / 4%  34.0% / 100%     0.0% / 2%
New York              0.0% / 0%   7.3% / 100%     0.0% / 0%    2.4% / 68%  49.0% / 100%     0.0% / 2%
Berlin                0.0% / 0%   9.1% / 100%     0.0% / 0%   8.5% / 100%  59.0% / 100%     0.0% / 2%
Helsinki              0.0% / 0%  15.2% / 100%     0.0% / 0%  18.4% / 100%  66.4% / 100%     0.0% / 5%
Points missed by RadiusHasher: 0
```

## Fix 1: use larger cells

Take a shorter geohash, so that the rule holds. For 1 km in Berlin that is 5 characters. Use the width at your highest latitude,
not the one at the equator.

This is correct and needs no new code. The cost is extra rows. For 1 km in Berlin, 9 cells of precision 5 cover about 41 times the
area of the circle. If the places are spread evenly, you load 41 rows for each one that you keep.

You can also keep 6 characters and add a second ring of neighbors: 25 cells, about 3.6 times the area of the circle. The rule is
then: number of rings times the smaller side must be at least the radius.

## Fix 2: use a spatial index

If your database has one, use it and forget about cells. In PostGIS that is a `geography` column with a GiST index, and
`ST_DWithin` for the search. SQL Server has `geography` and spatial indexes too.

## Fix 3: use a plain box instead of geohashes

If your database can filter on two number columns, you may not need geohashes at all. Select the rows in a box around the user, then
calculate the real distance:

```cs
double dLat = radiusMeters / 111_000, dLng = dLat / Math.Cos(lat * Math.PI / 180);
// SELECT ... WHERE lat BETWEEN @lat - @dLat AND @lat + @dLat AND lng BETWEEN @lng - @dLng AND @lng + @dLng, then filter by distance
```

Two details matter. Use 111,000 meters per degree and not the common 111,320, which makes the box a little smaller than the circle.
And divide by the cosine of the latitude, or the box is too narrow. In my test this box contained the whole circle up to a radius of
100 km at latitude 80. It loads about 1.3 rows for each one that you keep.

It fails at the date line, because the longitude jumps from 180 to -180 there. For searches right next to that line in Fiji, the box
lost a third of the points within 1 km. Also, a normal index narrows down only one of the two ranges, so in a very large table the
database can read a whole strip of the map.

## Fix 4: calculate the cells that the circle touches

This is what `RadiusHasher` does. It returns every cell that the circle touches, for any radius and latitude:

```cs
HashSet<string> cells = new RadiusHasher().GetHashes(lat, lng, 1_000, 6);
// SELECT ... WHERE geohash6 IN (cells), then filter by RadiusHasher.GetDistanceMeters
```

For 1 km in Berlin this gives 14 cells on average, with 2.0 times the area of the circle. In the program above it missed no
point. You still need the distance filter, and the precision must be the length of the hashes in your column.

Whichever fix you choose, add one test: compare the result with a loop over all rows, at your highest latitude and with your largest
radius. If you do not want to write that test,
[check-search.cs](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/scripts/check-search.cs) is a
single file that does it. Put a call to your search into it. It does not need this library.