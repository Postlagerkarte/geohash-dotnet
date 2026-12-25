# geohash-dotnet

[![NuGet version](https://img.shields.io/nuget/v/geohash-dotnet.svg)](https://www.nuget.org/packages/geohash-dotnet)
[![NuGet downloads](https://img.shields.io/nuget/dt/geohash-dotnet)](https://www.nuget.org/packages/geohash-dotnet)
[![CI](https://github.com/postlagerkarte/geohash-dotnet/actions/workflows/ci.yml/badge.svg)](https://github.com/postlagerkarte/geohash-dotnet/actions/workflows/ci.yml)

Which places are within 1 km? Who delivers to this address? Answer both in .NET, with the database you already have.

[![A map of Greenwich with a 1 km circle, the cells that it touches, and places inside and outside the circle](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/playground-nearby.png)](https://postlagerkarte.github.io/geohash-dotnet/#r/51.4779,-0.0015,1000,6)

*Everything within 1 km of the Royal Observatory in Greenwich. Green places are in the circle. Yellow ones are in a cell but too far
away. The database never loads the rest. (Sample places.)*

[**Try it on a map**](https://postlagerkarte.github.io/geohash-dotnet/), right in your browser.

This page explains what the library can do and when you need it, with almost no code. If a coding agent writes your code, give it
[these instructions](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/SKILL.md). If you
write it yourself, start with the
[API reference](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md).

## What you can build

### "What is near me?"

*Store finders, nearby drivers, listings around an address.*

Picture a grid over the world map in which every cell has a short name. The Cutty Sark in London is in cell `gcpuzu`, about
760 x 610 m. Such a name is called a geohash. You save it with every place, as ordinary text.

To search, the library lists the cells that your circle touches. Your database looks up those names with a normal index, and
a distance check removes the few places just outside the circle. There is no need to calculate the distance to every row.

### "Which zones is this point in?"

*Delivery areas, service regions, geofences for vehicles.*

You have areas drawn on a map and a point, such as a customer's address. The library keeps the areas in memory and tells you
which ones contain the point. Areas can overlap, have holes, or consist of several parts. In our benchmark, a lookup among
10,000 zones takes less than a microsecond.

### "What is inside this area?"

*Apartments in a part of town, customers in a sales territory, a shape that a user draws.*

Someone looks for an apartment in central Berlin, inside the ring of the city railway. This is the first idea with any shape
instead of a circle: the library fills the shape with cells, and your database looks them up. An exact check then removes the
places that are in a cell but outside the line.

[![Central Berlin inside the city railway ring, drawn as a polygon and covered with geohash cells](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/playground-area.png)](https://postlagerkarte.github.io/geohash-dotnet/)

*The area inside the railway ring, roughly drawn (dashed line), and the cells that cover it.*

## Why not let the model write it?

It can, and the result will probably look right. That is the problem: when this kind of code is wrong, it usually gives no
error. Some results are just missing.

A common solution for nearby search takes the cell you are in and the 8 cells around it. Here is that method with a 5 km
search in Berlin. Everything in the pink area is missed, 13% of the circle:

![A 5 km circle in Berlin: the 9 neighboring cells do not cover its western part](https://raw.githubusercontent.com/postlagerkarte/geohash-dotnet/master/docs/playground-nine-cells.png)

The places closest to you are all there, so a quick test passes. The error also depends on where you are, because cells get
narrower towards the poles.
[This article](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/nearby-search-misses-results.md) measures it.

With the library, your agent does not have to solve this again in every project:

- **The hard cases are done.** Circles and areas work across the date line and around the poles, and areas can have holes.
- **The results are checked.** The tests compare them with brute-force searches and with NetTopologySuite, an established
  geometry library. We used AI agents to write version 4 too, which is why these tests matter.
- **There is less to review.** You get a few calls to a tested package instead of geometry code that somebody has to understand
  and maintain.

This is all it takes to find out who delivers to an address:

```csharp
var zones = new ZoneIndex<string>(deliveryAreas); // shop names and their areas
var shops = zones.Find(latitude, longitude);      // who delivers here?
```

If all you need is to turn a point into a geohash, let the model write it. That takes about 20 lines. The library is for
searches and areas.

## Give it to your agent

Describe what you want, and tell your agent where the instructions are. For example:

```
Add a "stores near me" search to this project with the NuGet package geohash-dotnet.
First read https://postlagerkarte.github.io/geohash-dotnet/llms.txt
```

The instructions are a skill: a short file that says which part of the library fits which task, what changed in version 4, and
which mistakes give wrong results without an error. To keep it in your project, copy the
[skill folder](https://github.com/postlagerkarte/geohash-dotnet/tree/master/skills/geohash-dotnet) to the place where your agent
looks for skills. It is also in the NuGet package, but agents usually do not look there on their own.

## Good to know

- It runs on .NET Core 3.0 and later, including .NET 8+, but not on .NET Framework. It has no dependencies.
- It runs inside your application. There is no service to call and no API key.
- If you use NetTopologySuite, add
  [geohash-dotnet.NetTopologySuite](https://www.nuget.org/packages/geohash-dotnet.NetTopologySuite).

## More

- [API reference](https://github.com/postlagerkarte/geohash-dotnet/blob/master/skills/geohash-dotnet/references/api.md), with
  code, if you do want to write it yourself
- [Load zones from GeoJSON](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/zones-from-geojson.md)
- [Upgrading to version 4](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/upgrading-to-4.md)
- [Areas across the date line and around the poles](https://github.com/postlagerkarte/geohash-dotnet/blob/master/docs/exact-polygons-dateline-poles.md)
- [Benchmarks](https://github.com/postlagerkarte/geohash-dotnet/tree/master/benchmarks)

Questions and bugs: [GitHub issues](https://github.com/postlagerkarte/geohash-dotnet/issues).
License: [MIT](https://github.com/postlagerkarte/geohash-dotnet/blob/master/LICENSE).
