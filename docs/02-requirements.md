# Xraypro requirements

classification: [ATTN-PUBLIC]

- **Scope:** What must the library do, and within which constraints?
- **Keywords:** requirements, SAR, MTI, GMTI, plots, tracks, weather, PPI, spokes, OSM, elevation, licence, platforms, modules, CPU, GPU
- **Status:** current
- **Updated:** 2026-12-22
- **Sources:** owner requirements and decisions of 2026-12-22

This page is normative. It changes only by owner decision.

## Purpose

- The library generates radar products: synthetic aperture radar (SAR) images, moving target indication (MTI) plots and tracks, weather, and plan position indicator (PPI) pictures.
- The first user is a C# backend with an Angular frontend. The library stays modular, generic and flexible, so other applications can use it.

## World

- One or more aircraft carrying radars are always flying. The simulated world is a radius around each of them.
- The requesting application sets the region per aircraft.

## Request inputs

- For its radar modes, the application supplies slant range, swath width, sector angle and sector beam width.
- **Sector angle** is the opening of the whole sector. **Sector beam width** is the width of the single radar beam.
- The direction of the sector's centre is a separate, required input. Each request states whether it counts from true north or from the aircraft's nose. Both are supported and neither is a default: a request without the reference is rejected with a clear message.

## SAR images

- An image is made only on request. Its area is given in one of three ways: a geographic point as the image centre with a swath width, a slant range with a swath width, or a four-point polygon.
- Each result returns the exact ground corners and the orientation of its image. The request takes an optional orientation.
- Neighbouring images show the same buildings, estimated heights, trees and parked cars where they touch or overlap, whatever the order of the requests.
- Imaging along a line is the application's task: it requests one image after another. The library has no such feature.
- OpenStreetMap (OSM) data says what the area contains: buildings, trees, streets, cars and so on.
- OSM is the authority for buildings. Buildings with their heights, streets, bridges and props such as windmills match the OSM data exactly. Where OSM has no building height, an estimate is allowed and is marked as estimated.
- Trees and cars do not have to be exact.
- The first images show parked cars only. Moving vehicles are required before the project counts as finished. They are the same simulated vehicles as in MTI, drawn as a real SAR shows them: displaced or smeared by their motion.
- The position of the radar relative to the area (altitude, distance, bearing) determines the radar shadows.
- Realism level: correct geometry with simplified reflections.
- Rendering is done directly in C#. Versions with and without a graphics card are both built; the one without comes first.

## MTI plots and tracks

- Other aircraft, ground vehicles and vessels are simulated in the radius all the time.
- A scan request names one data type (air, ground or maritime) and a sector. It returns the plots and tracks of that type in that sector.
- One request covers one data type, because a radar mode rejects the others as clutter.
- Tracks come directly from the simulation first. A tracker that derives them from plots follows later.

## Weather

- Volumetric weather is simulated in the radius all the time.
- A sector request returns spokes. Each spoke has an azimuth and an elevation direction angle, and an azimuth and an elevation opening angle.
- Each spoke holds blocks with a value from 0 to 1023, the precipitation intensity.

## PPI

- A PPI picture is made on request from elevation data, OSM data and simulated props.
- It is returned as spokes and blocks, like weather.

## Constraints

- **Language:** the core is C#.
- **Platforms:** Windows and Linux.
- **Modules:** Core (shared types and interfaces), Geo (OSM, terrain, height estimates), World (the simulation around each aircraft, and props), Weather, Mti, Ppi and Sar, plus a small demo program. Each module is usable on its own.
- **SAR ray tracing** sits behind an interface, so the graphics-card version can be added after `0.1.0`.
- **Elevation data** must be free for commercial use. Its source is replaceable.
- **Version `0.1.0`** is a tagged version on GitHub with all modules, without a graphics card, with the demo program and documentation.
- **Finished** means `0.1.0`, plus moving vehicles in SAR images, plus the graphics-card version. Publishing a package needs a separate owner decision.
- **First test place:** Friedrichshafen, Germany.
