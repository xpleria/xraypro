# Research: published test references

classification: [ATTN-PUBLIC]

- **Scope:** Which published values can serve as independent test expectations for coordinates, geodesics and the simulation random stream?
- **Keywords:** S3, WGS 84, ECEF, ENU, EPSG:25832, geodesic, Philox, known-answer test
- **Status:** forge: active
- **Updated:** 2026-12-22
- **Sources:** [testing design](50-radar-products-design/80-testing.md); publisher artifacts linked below, all read 2026-12-22.

## WGS 84 geographic 3D and Earth-centred Cartesian

Compare each direction independently with the published counterpart, not only forward followed by inverse. `h` is ellipsoidal height; `X,Y,Z` are ECEF. Angular order below is explicit. Decimal places are as published, not a claim of accuracy.

| Publisher fixture | Geographic input, with order noted (degrees, degrees, m) | ECEF X Y Z (m) | Precision or tolerance reported |
| --- | --- | --- | --- |
| PROJ GIGS high latitude | `150 80 1214.137` (lon, lat, h) | `-962479.5924 555687.8517 6260738.6526` | 0/0/3 decimal places and 4/4/4; fixture tolerance 0.01 m |
| PROJ GIGS southern hemisphere | `-60 -30 -526.476` (lon, lat, h) | `2763900.3489 -4787215.8313 -3170110.4974` | 0/0/3 and 4/4/4; fixture tolerance 0.01 m |
| PROJ GIGS near the antimeridian | `-179.99706624 70.00490733 -223.6178` (lon, lat, h) | `-2187336.719 -112 5971017.093` | 8/8/4 and 3/0/3; fixture tolerance 0.01 m |
| PROJ GIGS equator | `0 0 0` (lon, lat, h) | `6378137 0 0` | integers; fixture tolerance 0.01 m |
| PROJ EPSG no-grid | `55.0 12.0 10.0` (lat, lon, h) | `3586475.2672 762328.8513 5201391.7147` | 1/1/1 and 4/4/4; fixture tolerance 0.1 mm |
| GeographicLib CartConvert (high altitude) | `33.3 44.4 6000` (lat, lon, h) | `3816209.60 3737108.55 3485109.57` | 1/1/0 and 2/2/2; no asserted tolerance in the manual example |

Sources: OSGeo PROJ 9.6.2, [GIGS Geographic Geocentric Conversions, test 5201, v2.0_2011-09-28](https://github.com/OSGeo/PROJ/blob/9.6.2/test/gigs/5201.gie), publishes the ECEF-to-geographic direction in legacy PROJ longitude-first ordering (the file explicitly substitutes its EPSG:4326 entry for 4979; it retains the height column). OSGeo PROJ 9.9.0, [EPSG No Grid tests](https://github.com/OSGeo/PROJ/blob/9.9.0/test/gie/epsg_no_grid.gie), publishes the EPSG:4979/4978 pair. GeographicLib, [CartConvert(1), EXAMPLES](https://geographiclib.sourceforge.io/C++/doc/CartConvert.1.html), live manual, publishes the 6,000 m forward example; the expected reverse input is rounded to centimetres. The PROJ fixture tolerance is a regression setting, not survey accuracy. For a reverse assertion that mixes degrees with metres, declare separate units/tolerances or compare positional residuals in metres; do not apply `0.01` to degrees. No orbital-height pair is proposed.

## Local east, north, up

IOGP, [Geomatics Guidance Note 7-2, publication 373-7-2, September 2019](https://www.iogp.org/wp-content/uploads/2019/09/373-07-02.pdf), §4.1.2, pp. 98–99, method EPSG:9836. Subtract the origin ECEF vector before rotating. With origin latitude `φ` and longitude `λ`, the rows of the ECEF-to-ENU rotation are `(-sin λ, cos λ, 0)`, `(-sin φ cos λ, -sin φ sin λ, cos φ)` and `(cos φ cos λ, cos φ sin λ, sin φ)` respectively; use radians in trig functions. The transpose is the reverse rotation, followed by adding the origin back.

- Origin ECEF X/Y/Z: `3652 755.3058`, `319 574.6799`, `5201 547.3536` m (4 decimal places; spaces are thousands separators as printed).
- Point ECEF X/Y/Z: `3771 793.968`, `140 253.342`, `5124 304.349` m (3 decimal places).
- Expected east/north/up: `-189 013.869`, `-128 642.040`, `-4 220.171` m (3 decimal places).

The numeric example is also printed in OSGeo [PROJ 9.6 topocentric conversion](https://proj.org/en/9.6/operations/conversions/topocentric.html), without the thousands separators; it is a cross-check of transcription, not an independent surveyed control point.

## Transverse Mercator: ETRS89 / UTM zone 32N

IOGP [EPSG:25832](https://epsg.org/crs_25832/ETRS89-UTM-zone-32N.html), live registry entry: this is ETRS89/GRS 1980. Do not equate it with WGS 84 / UTM 32N or swap E/N. OSGeo [PROJ 9.9.0 EPSG No Grid tests](https://github.com/OSGeo/PROJ/blob/9.9.0/test/gie/epsg_no_grid.gie) provide one exact-CRS regression pair:

| Source CRS input (lat, lon, degrees) | EPSG:25832 output (E, N, m) | Published tolerance |
| --- | --- | --- |
| `55.0 12.0` | `691875.6321 6098907.8250` | `0.1 mm` test tolerance; input 1 decimal place per angle, output 4 per axis |

A second exact-CRS published pair and a control point near Baden-Württemberg with stated accuracy were **not found**. GeographicLib's [Transverse Mercator test data description](https://geographiclib.sourceforge.io/C++/doc/transversemercator.html), live, uses WGS 84; useful for a separate projection-kernel test, but not a GRS 1980 expected answer at this tolerance. No local or converted replacement is supplied.

## WGS 84 ellipsoidal distance and direction

GeographicLib [Python 2.1 `test_geodesic.py`](https://github.com/geographiclib/geographiclib-python/blob/v2.1/geographiclib/test/test_geodesic.py), first three `GeodesicTest.testcases`. `azi2` is the forward direction at endpoint 2, not the back bearing. Compare angular differences modulo a turn; the second line deliberately keeps the source's unrolled longitude. These are decimal literals, not surveyed input. Endpoint angles print to 5 decimal places; azimuths to 15/15, 15/15 and 14/14; distances to 10, 10 and 9 respectively. The publisher's inverse assertions use deltas of `1e-8` m for distance and `1e-13` degrees for azimuths.

| Point 1 lat lon (°) | Point 2 lat lon (°) | Azi1, azi2 (°) | Distance (m) |
| --- | --- | --- | --- |
| `35.60777 -139.44815` | `-11.17491 -69.95921` | `111.098748429560326 129.289270889708762` | `8935244.5604818305` |
| `55.52454 106.05087` | `77.03196 197.18234` | `22.020059880982801 109.112041110671519` | `4105086.1713924406` |
| `-21.97856 142.59065` | `41.84138 98.56635` | `-32.44456876433189 -41.84359951440466` | `8394328.894657671` |

## Philox 4×32-10

D. E. Shaw Research, [Random123 v1.14.0 `tests/kat_vectors`](https://github.com/DEShawResearch/random123/blob/v1.14.0/tests/kat_vectors#L27-L29), all three `philox4x32 10` entries. Units: unsigned 32-bit words printed as eight hexadecimal digits per word. Read the words in the printed order, not as a byte stream or reversed multiword integer. Require exact agreement.

| Counter (4 words) | Key (2 words) | Expected result (4 words) |
| --- | --- | --- |
| `00000000 00000000 00000000 00000000` | `00000000 00000000` | `6627e8d5 e169c58d bc57ac4c 9b00dbd8` |
| `ffffffff ffffffff ffffffff ffffffff` | `ffffffff ffffffff` | `408f276d 41c83b0e a20bc7c6 6d5451fd` |
| `243f6a88 85a308d3 13198a2e 03707344` | `a4093822 299f31d0` | `d16cfe09 94fdcceb 5001e420 24126ea1` |

The publisher's [v1.14.0 licence](https://github.com/DEShawResearch/random123/blob/v1.14.0/LICENSE) is BSD 3-Clause: “Redistribution and use in source and binary forms, with or without modification, are permitted provided that the following conditions are met”. Retain the copyright notice, conditions and disclaimer for redistributed source portions (or reproduce them with binary redistributions), and do not imply endorsement. The vectors test the simulation PRNG, not a security primitive.

## Verification and handoff

Compared exact decimal/hex tokens against the cited source text, preserving signs, trailing zeroes and word order. Checked six ECEF rows, one ENU worked example, one EPSG:25832 pair, three geodesic rows and three Philox rows. These are published answers, not results from an Xraypro implementation. The S3 implementer still needs to run direct and inverse tests against them and keep the cited accuracy or tolerance distinct from display precision.

## Local input data for S6 and S7

Target box: 47.645–47.665° N, 9.460–9.500° E. Sources and downloaded bytes checked 2026-12-22. The eight public downloads total **226,647,550 bytes**; none required a login or fee. Only the inventory is versioned. Checksums below are SHA-256 of the downloaded objects, not of extracted members. Reuse notices are in [note 41](41-radar-products-data-sources.md).

### LGL Baden-Württemberg: ATKIS DGM1

Six public [Open GeoData DGM1](https://opengeodata.lgl-bw.de/#/(sidenav:product/dgm1)) packages intersect the box. HTTP last-modified date is 2026-07-18 for all six; that is the package date, not the survey date. The child CSVs label the source currency as 2020-01-30 and, for the `_2023` subtiles, the update as 2023-02-20. The CSVs embedded alongside the XYZs declare horizontal `ETRS89_UTM32`, vertical `DE_DHHN2016_NH` (normal heights), and height anomaly model `DE_AdV_GCG2016_QGH`. The [linked LGL ATKIS DGM1 ALS_2 metadata record](https://metadaten.geoportal-bw.de/geonetwork/srv/api/records/8ca22d63-e92d-4ca1-879e-68f62978b21a/formatters/xsl-view?output=pdf&language=ger&approved=true), dated 2024-09-27, identifies EPSG:25832 and EPSG:7837. Use the open delivery licence bundled in these ZIPs; the older catalogue record describes other delivery terms.

| LGL archive | Bytes | SHA-256 | XYZ members present |
| --- | ---: | --- | ---: |
| [533 / 5276](https://opengeodata.lgl-bw.de/data/dgm/dgm1_32_533_5276_2_bw.zip) | 2,853,468 | `4c6c6fec32c0f49afa60e74fc7c6f64b79f21251538cd29b6c569d5c0a89a5be` | 1 |
| [533 / 5278](https://opengeodata.lgl-bw.de/data/dgm/dgm1_32_533_5278_2_bw.zip) | 12,769,440 | `93780fdc3a90d6e514bff4c481ce2aeea68f08c1e99a8801d5c71c6d9c5e054a` | 4 |
| [535 / 5276](https://opengeodata.lgl-bw.de/data/dgm/dgm1_32_535_5276_2_bw.zip) | 5,185,098 | `cf905d6d400ef8a59fabad55bf77ede737490c15448188f749b9a9c5b2ee1235` | 2 |
| [535 / 5278](https://opengeodata.lgl-bw.de/data/dgm/dgm1_32_535_5278_2_bw.zip) | 12,189,134 | `eefbd4aed6762886cf46619d1dc84c25e71d1b6f8a67712173a12c737e5a73d9` | 4 |
| [537 / 5276](https://opengeodata.lgl-bw.de/data/dgm/dgm1_32_537_5276_2_bw.zip) | 11,544,345 | `d1ad23cae1fa16cccaa95bacc051d27ba884d9bd715293acc2d566dd105b0f25` | 4 |
| [537 / 5278](https://opengeodata.lgl-bw.de/data/dgm/dgm1_32_537_5278_2_bw.zip) | 12,277,496 | `9bec1542bbdbff2599bbdf552b6291c7ed92ef2babc293fc8766837e4efc3132` | 4 |

**Coverage is not the package grid.** Each present XYZ has 1,000,000 rows on the 1 m grid; no numeric NoData convention was declared in the inspected XYZ/CSV, and no sentinel was observed in the delivered elevations. Some CSVs have no corresponding XYZ. Three such missing subtiles intersect the box: `(534,5276)`, `(535,5276)`, `(536,5276)` in kilometres, indexed by lower-left UTM corner. The uncovered area is the part of the box south of N 5,277,000 m and west of E 537,000 m (about 1.7% of the box, estimated by intersecting the projected corner polygon with the missing subtile rectangles). All other intersecting subtiles are present. Treat an absent subtile as missing, not as zero elevation. The approved lakefront block is outside this gap.

### Copernicus GLO-30 Public

- Object: [N47 E009 Cloud Optimized GeoTIFF](https://copernicus-dem-30m.s3.amazonaws.com/Copernicus_DSM_COG_10_N47_00_E009_00_DEM/Copernicus_DSM_COG_10_N47_00_E009_00_DEM.tif), **39,943,901 bytes**, `ca0b7567f5e12b8c814500bcf434855fb2a1084248bb80d3c80a91169887817c`.
- Release: the [Registry of Open Data on AWS](https://registry.opendata.aws/copernicus-dem/) identifies the bucket as the Copernicus DEM 2021 release. Object last modified 2022-05-09 14:26:37 UTC; the tile itself provides no release tag. The [bucket readme](https://copernicus-dem-30m.s3.amazonaws.com/readme.html) identifies the source as GLO-30 DGED.
- File tags: WGS 84 (EPSG:4326), geographic degrees, `PixelIsPoint`, 3,600 × 3,600 float32, one arcsecond per axis; first sample at 9° E, 48° N. This covers the full box. No embedded vertical CRS or GDAL NoData tag; the samples in and immediately around the box are finite. The publisher's [Product Handbook v6.1, §1.2](https://dataspace.copernicus.eu/sites/default/files/media/files/2026-10/geo1988-copernicusdem-spe-002_producthandbook_i6.1.pdf) specifies EGM2008 (EPSG:3855), metres, for the source product. That vertical reference is documentary, not read from the TIFF.

### OpenStreetMap regional extract

- Object: [Geofabrik Regierungsbezirk Tübingen, dated PBF](https://download.geofabrik.de/europe/germany/baden-wuerttemberg/tuebingen-regbez/tuebingen-regbez-261221.osm.pbf), **129,884,668 bytes**, `cf549f7cf09a276a70f2041bd8b0d939f1928b6be5efb5a3c3dadd934016c3d1`. Local MD5 matched the [publisher's checksum](https://download.geofabrik.de/europe/germany/baden-wuerttemberg/tuebingen-regbez/tuebingen-regbez-261221.osm.pbf.md5) `411fdb38034fdc31998f83bcc77c7373`.
- This is the smallest containing extract offered in the [Geofabrik region hierarchy](https://download.geofabrik.de/europe/germany/baden-wuerttemberg/tuebingen-regbez.html); no smaller Geofabrik subregion listed. The [publisher's clip polygon](https://download.geofabrik.de/europe/germany/baden-wuerttemberg/tuebingen-regbez/tuebingen-regbez.geojson) contains the entire box. That confirms extract extent, not completeness of mapped objects.
- Decoded PBF header: schema `OsmSchema-V0.6`, replication sequence `4994`, replication timestamp `2026-12-21T21:22:51Z`. Bounds in geographic degrees are 8.645593–10.621° E and 47.38343–48.6348° N. The header does not encode a CRS identifier or height datum. Latitude/longitude are OSM geographic coordinates, not raster cells; raster NoData is inapplicable. An absent height tag is not zero.

**Handoff:** S6/S7 can use these inputs locally. Keep DGM1 normal heights and GLO-30 EGM2008 heights distinct; use the full-box GLO-30 fixture for its separate source test. No fallback or fill for the DGM1 gap is selected by this inventory.
