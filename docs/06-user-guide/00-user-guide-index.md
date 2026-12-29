# User guide index

classification: [ATTN-PUBLIC]

- **Scope:** Which page explains which part of the library to its user?
- **Keywords:** user guide, index, modules, examples, backend
- **Status:** current
- **Updated:** 2026-12-29
- **Sources:** the pages of this folder

Start with the [README](../../README.md): it installs a package and makes a first image without any data. Then read the page of each module you use. A first picture of your own needs only the README.

To run the example of a module page, make a console program as the README does, outside a clone, and add the package of that module, for instance `dotnet add First/First.csproj package Xpleria.Xraypro.Weather`; the MTI example needs `World` as well. The examples of Core, World, Weather, Mti, Ppi and the first image run without data files. Those of Geo and the web backend need your files; the one of Sar is a part of a program, with the scene, radar and place from you.

**Every C# block in this guide is compiled by the tests,** so it fits the version it lies beside. The tests also run them, except the web program with map data, which is compiled only. The current version is `0.2.1`: a NuGet package for each module except `Sar.Gpu`, which is not ready yet, and the source code with a tag on GitHub. The interface can still change in later versions.

**.NET versions:** the modules support .NET 8 and .NET 10. To build them from source you need the .NET 10 SDK; an application that uses the packages doesn't. The demos need .NET 10. [Known limits](90-known-limits.md#net-8) says what to know about .NET 8.

| Page | What it answers |
| --- | --- |
| [10-core.md](10-core.md) | How do I state a radar, a direction, a sector and an area, and what does every product carry? |
| [20-geo.md](20-geo.md) | How do I get real terrain, buildings and roads, and which duties come with the data? |
| [30-world.md](30-world.md) | How do I simulate radar aircraft, targets and parked cars? |
| [40-weather.md](40-weather.md) | How do I get rain as the radar sees it? |
| [50-mti.md](50-mti.md) | How do I get plots and tracks of moving targets? |
| [60-ppi.md](60-ppi.md) | How do I get the ground picture of a rotating radar? |
| [70-sar.md](70-sar.md) | How do I make radar images, one or several that match? |
| [80-web-backend.md](80-web-backend.md) | How do I use the library in a C# backend with a web frontend? |
| [90-known-limits.md](90-known-limits.md) | What can the library not do? |

## Words

- **Azimuth:** the direction on the map, in degrees clockwise from true north.
- **Elevation angle:** the direction up or down, in degrees from the horizontal; up counts positive.
- **Sector:** the part of the surroundings a scan covers: azimuth, elevation and distance, each with its limits.
- **Swath:** the strip or square of ground that a SAR image covers; its width is `SwathWidthMetres`.
- **PPI** (plan position indicator): the ground picture around the radar, as seen on a round radar screen.
- **Line of sight:** the straight line from the radar to a point.
- **dB:** a ratio on a logarithmic scale; 10 dB is ten times the power, -10 dB a tenth.
- **dBZ:** the usual scale of weather radar for how strongly rain echoes; more is heavier rain.
- **False alarm:** a plot where there is no target.
- **Double reflection:** an echo that bounces twice, for example from the ground to a wall and back; it shows as a bright line at the foot of the wall.

## New to radar

- **A radar sends a short signal and times the echo.** So it measures the straight distance from itself, the **slant range**, not the distance on the map.
- **What lies behind a hill or a house is not reached.** It stays empty: a radar shadow.
- **A beam** is the narrow direction the antenna looks in. A scan goes through many of them. The result comes as **spokes**, one per beam, divided along their length into **blocks**.
- **Weather** shows rain, **Ppi** the ground around the aircraft, both as spokes and blocks.
- **MTI** (moving target indication) finds things that move. A **plot** is one measurement, a **track** a target followed over time.
- **SAR** (synthetic aperture radar) makes a sharp picture of one area from a stretch of flight. It looks sideways and down, so roofs and walls lean towards the aircraft.
